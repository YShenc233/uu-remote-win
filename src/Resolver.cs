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
    internal static class Resolver
    {
        // Windows' resolver is always tried first. TCP is a second opinion for A records.
        internal static async Task<IPAddress[]> SystemLookup(string name)
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(name);
            return addresses.Where(Protocol.PublicIP).Distinct().Take(3).ToArray();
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

        static void SkipName(BinaryReader r)
        {
            int total = 0;
            while (true)
            {
                int len = r.ReadByte();
                if (len == 0) return;
                if ((len & 192) == 192) { r.ReadByte(); return; }
                total += len + 1;
                if (len > 63 || total > 255 || r.ReadBytes(len).Length != len)
                    throw new InvalidDataException();
            }
        }

        static int Number(BinaryReader r)
        {
            return 256 * r.ReadByte() + r.ReadByte();
        }

        internal static IPAddress[] Answers(byte[] question, byte[] packet)
        {
            var ips = new List<IPAddress>();
            using (var r = new BinaryReader(new MemoryStream(packet)))
            {
                int id = Number(r), flags = Number(r), count = Number(r), answers = Number(r);
                if (id != 256 * question[0] + question[1] || (flags & 0xfa0f) != 0x8000 ||
                    count != 1 || answers > 128) throw new InvalidDataException();
                r.ReadUInt32();
                for (int i = 12; i < question.Length; i++)
                    if (question[i] != r.ReadByte()) throw new InvalidDataException();
                for (int i = 0; i < answers; i++)
                {
                    SkipName(r);
                    int type = Number(r), cls = Number(r);
                    r.ReadUInt32();
                    int length = Number(r);
                    byte[] address = r.ReadBytes(length);
                    if (length != address.Length) throw new EndOfStreamException();
                    if (type == 1 && cls == 1 && length == 4)
                    {
                        IPAddress ip = new IPAddress(address);
                        if (Protocol.PublicIP(ip) && !ips.Contains(ip)) ips.Add(ip);
                    }
                }
            }
            return ips.Take(3).ToArray();
        }

        internal static async Task<IPAddress[]> TcpLookup(string name, CancellationToken stop)
        {
            var query = Question(name, BitConverter.ToUInt16(Guid.NewGuid().ToByteArray(),0));
            using (var client = new TcpClient())
            using (stop.Register(client.Close))
            {
                await client.ConnectAsync(IPAddress.Parse("223.5.5.5"),53);
                NetworkStream s = client.GetStream();
                await Protocol.Write(s,(byte)(query.Length >> 8),(byte)query.Length);
                await Protocol.Write(s,query);
                byte[] n = await Protocol.Read(s,2);
                int size = n[0]*256 + n[1];
                if (size < 12 || size > 8192) throw new InvalidDataException();
                return Answers(query,await Protocol.Read(s,size));
            }
        }
    }
}
