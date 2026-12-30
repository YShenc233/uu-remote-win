using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UULink
{
    internal sealed class Answer
    {
        internal readonly IPAddress[] Addresses;
        internal readonly int Lifetime;
        internal Answer(IEnumerable<IPAddress> addresses, int seconds)
        {
            Addresses=addresses.Where(Protocol.PublicIP).Distinct().Take(16).ToArray();
            Lifetime=Math.Min(120,Math.Max(0,seconds));
        }
    }

    internal static class Resolver
    {
        // ResolveAsync sends only the allowed hostname, never credentials or payloads.
        internal static async Task<Answer> ResolveAsync(string name, string server, CancellationToken stop)
        {
            if (!Protocol.Allowed(name)) throw new InvalidDataException();
            if (server != "system") return await TcpLookup(name,server,stop);
            var query = Dns.GetHostAddressesAsync(name);
            // Framework DNS has no CancellationToken. Observe a late failure even after timeout.
            var timeout = Task.Delay(Timeout.Infinite,stop);
            if (await Task.WhenAny(query,timeout) != query)
            {
                Observe(query);
                stop.ThrowIfCancellationRequested();
            }
            return new Answer(await query,0); // Windows already manages the system TTL.
        }

        static void Observe(Task query)
        {
            query.ContinueWith(t => { var ignored=t.Exception; },
                CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
        }

        static void Number(Stream stream, int value)
        {
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        internal static byte[] Question(string name, int id)
        {
            if (!Protocol.Allowed(name)) throw new InvalidDataException();
            using (var msg = new MemoryStream())
            {
                Number(msg,id);
                Number(msg,256); // RD
                Number(msg,1);
                msg.Write(new byte[6],0,6);
                foreach (string label in name.Split('.'))
                {
                    msg.WriteByte((byte)label.Length);
                    byte[] ascii = Encoding.ASCII.GetBytes(label);
                    msg.Write(ascii,0,ascii.Length);
                }
                msg.WriteByte(0);
                Number(msg,1); Number(msg,1);
                return msg.ToArray();
            }
        }

        static int U16(byte[] bytes,ref int p)
        {
            if (p<0 || p+2>bytes.Length) throw new InvalidDataException();
            int n=bytes[p]*256+bytes[p+1]; p+=2;
            return n;
        }

        // DNS pointers may only refer to earlier names. Limit both output and traversal.
        static string ReadName(byte[] data,ref int cursor)
        {
            var name=new StringBuilder();
            int p=cursor, resume=-1, hops=0;
            while (p<data.Length)
            {
                int len=data[p++];
                if (len==0)
                {
                    cursor=resume<0?p:resume;
                    return name.ToString().ToLowerInvariant();
                }
                if ((len & 192)==192)
                {
                    if (p>=data.Length || ++hops>32) throw new InvalidDataException();
                    int offset=((len & 63)<<8)|data[p++];
                    if (offset<12 || offset>=p-2) throw new InvalidDataException();
                    if (resume<0) resume=p;
                    p=offset;
                    continue;
                }
                if (len>63 || p+len>data.Length) throw new InvalidDataException();
                if (name.Length>0) name.Append('.');
                for (int i=0;i<len;i++)
                {
                    byte c=data[p++];
                    if (c<33 || c>126 || c==46) throw new InvalidDataException();
                    name.Append((char)c);
                }
                if (name.Length>253) throw new InvalidDataException();
            }
            throw new InvalidDataException();
        }

        internal static Answer Parse(byte[] question, byte[] packet)
        {
            int p=0;
            int id=U16(packet,ref p),flags=U16(packet,ref p),count=U16(packet,ref p),answers=U16(packet,ref p);
            if (question.Length<17 || packet.Length<question.Length ||
                id!=256*question[0]+question[1] || (flags & 0xfa0f)!=0x8000 ||
                count!=1 || answers>128) throw new InvalidDataException();
            for (p=12;p<question.Length;p++)
                if (question[p]!=packet[p]) throw new InvalidDataException();

            int q=12;
            string host=ReadName(question,ref q);
            var aliases=new Dictionary<string,string>();
            var records=new List<KeyValuePair<string,IPAddress>>();
            int ttl=120;
            for (int i=0;i<answers;i++)
            {
                var owner=ReadName(packet,ref p);
                int type=U16(packet,ref p),cls=U16(packet,ref p);
                int high=U16(packet,ref p),low=U16(packet,ref p);
                int length=U16(packet,ref p), end=p+length;
                if (end>packet.Length) throw new InvalidDataException();
                if (cls==1 && (type==1 || type==5))
                {
                    if (high==0) ttl=Math.Min(ttl,low);
                    if (type==5)
                    {
                        string target=ReadName(packet,ref p);
                        if (p!=end || target.Length==0 || aliases.ContainsKey(owner)) throw new InvalidDataException();
                        aliases.Add(owner,target);
                    }
                    else
                    {
                        if (length!=4) throw new InvalidDataException();
                        var ip=new IPAddress(new byte[]{packet[p],packet[p+1],packet[p+2],packet[p+3]});
                        records.Add(new KeyValuePair<string,IPAddress>(owner,ip));
                    }
                }
                p=end;
            }
            // Out-of-order answers are legal. Only accept A records for the final CNAME.
            var seen=new HashSet<string>();
            while (aliases.ContainsKey(host))
            {
                if (!seen.Add(host) || seen.Count>16) throw new InvalidDataException();
                host=aliases[host];
            }
            return new Answer(records.Where(x=>x.Key==host).Select(x=>x.Value),ttl);
        }

        internal static IPAddress[] Answers(byte[] question,byte[] packet)
        {
            return Parse(question,packet).Addresses;
        }

        static async Task<Answer> TcpLookup(string name, string server, CancellationToken stop)
        {
            var query = Question(name, BitConverter.ToUInt16(Guid.NewGuid().ToByteArray(),0));
            using (var client = new TcpClient())
            using (stop.Register(client.Close))
            {
                await client.ConnectAsync(IPAddress.Parse(server),53);
                NetworkStream s = client.GetStream();
                await Protocol.Write(s,(byte)(query.Length >> 8),(byte)query.Length);
                await Protocol.Write(s,query);
                byte[] n = await Protocol.Read(s,2);
                int size = n[0]*256 + n[1];
                if (size < 12 || size > 8192) throw new InvalidDataException();
                return Parse(query,await Protocol.Read(s,size));
            }
        }
    }
}
