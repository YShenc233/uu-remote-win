using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace UULink
{
    // Only the SOCKS request and first handshake record are inspected.
    // No TLS endpoint, trust store or traffic decryption in the forwarding path.
    internal static class Protocol
    {
        internal const string ProbeHost = "api.nrd.nie.163.com";
        static readonly string[] Zones = {
            "nrd.nie.163.com", "uuyc.163.com", "uu.163.com", "gameviewer.com"
        };

        internal static bool Allowed(string host)
        {
            if (String.IsNullOrEmpty(host) || host.Length > 253) return false;
            foreach (string label in host.Split('.'))
            {
                if (label.Length < 1 || label.Length > 63 || label[0] == '-' ||
                    label[label.Length-1] == '-') return false;
                foreach (char c in label)
                    if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-'))
                        return false;
            }
            foreach (string zone in Zones)
                if (host == zone || host.EndsWith("." + zone, StringComparison.Ordinal))
                    return true;
            return false;
        }

        internal static bool PublicIP(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 16)
            {
                // Global unicast only. Exclude transition and documentation prefixes.
                if ((b[0] & 0xe0) != 0x20 || b[0] == 0x20 && b[1] == 2) return false;
                return !(b[0] == 0x20 && b[1] == 1 &&
                         (b[2] < 2 || b[2] == 13 && b[3] == 184));
            }
            int a = b[0], s = b[1], t = b[2];
            return !(a == 0 || a == 10 || a == 127 || a >= 224 ||
                a == 100 && s >= 64 && s <= 127 ||
                a == 169 && s == 254 || a == 172 && s >= 16 && s < 32 ||
                a == 192 && (s == 168 || s == 0 && (t == 0 || t == 2) || s == 88 && t == 99) ||
                a == 198 && (s == 18 || s == 19 || s == 51 && t == 100) ||
                a == 203 && s == 0 && t == 113);
        }

        internal static async Task<byte[]> Read(Stream stream, int count)
        {
            byte[] bytes = new byte[count];
            int pos = 0;
            while (pos < count)
            {
                int n = await stream.ReadAsync(bytes, pos, count - pos).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException();
                pos += n;
            }
            return bytes;
        }
        internal static Task Write(Stream stream, params byte[] bytes)
        {
            return stream.WriteAsync(bytes, 0, bytes.Length);
        }

        static int U16(byte[] b, int i)
        {
            if (i < 0 || i + 2 > b.Length) throw new InvalidDataException();
            return b[i] * 256 + b[i+1];
        }

        static int Skip(byte[] b, int pos, bool wide)
        {
            if (pos >= b.Length) throw new InvalidDataException();
            int next = pos + (wide ? 2 + U16(b,pos) : 1 + b[pos]);
            if (next > b.Length) throw new InvalidDataException();
            return next;
        }

        internal static string ServerName(byte[] message)
        {
            // One complete ClientHello only. Never repeat early application data.
            if (message.Length < 42 || message[0] != 1 || message[1] != 0 ||
                U16(message,2) != message.Length - 4) throw new InvalidDataException();
            int p = Skip(message,38,false); // session id
            p = Skip(message,p,true);        // cipher suites
            p = Skip(message,p,false);       // compression
            if (Skip(message,p,true) != message.Length) throw new InvalidDataException();
            string name = null;
            for (p += 2; p < message.Length; )
            {
                int type = U16(message,p);
                int end = Skip(message,p+2,true);
                p += 4;
                if (type == 0)
                {
                    if (name != null || end - p < 6 || U16(message,p) != end-p-2 ||
                        message[p+2] != 0 || U16(message,p+3) != end-p-5)
                        throw new InvalidDataException();
                    name = Encoding.ASCII.GetString(message,p+5,end-p-5).ToLowerInvariant();
                }
                p = end;
            }
            if (!Allowed(name)) throw new InvalidDataException("Unsupported UU server name");
            return name;
        }

        // The public IP in a numeric SOCKS request is advisory. Resolve the
        // permitted SNI independently; never open a tunnel to a caller-chosen IP.
        internal static async Task<string> Accept(Stream stream)
        {
            byte[] greeting = await Read(stream,2);
            if (greeting[0] != 5 || Array.IndexOf(await Read(stream,greeting[1]),(byte)0) < 0)
            {
                await Write(stream,5,255);
                throw new InvalidDataException();
            }
            await Write(stream,5,0);
            byte[] request = await Read(stream,4);
            byte status = 0;
            string host = null;
            if (request[0] != 5 || request[1] != 1 || request[2] != 0) status = 7;
            else if (request[3] == 3)
            {
                int n = (await Read(stream,1))[0];
                host = Encoding.ASCII.GetString(await Read(stream,n)).ToLowerInvariant();
                if (host.EndsWith(".", StringComparison.Ordinal))
                    host = host.Substring(0,host.Length-1);
                if (!Allowed(host)) status = 2;
            }
            else if (request[3] == 1 || request[3] == 4)
            {
                if (!PublicIP(new IPAddress(await Read(stream,request[3] == 1 ? 4 : 16))))
                    status = 2;
            }
            else status = 8;
            if (status == 0 && U16(await Read(stream,2),0) != 443) status = 2;
            await Write(stream,5,status,0,1,0,0,0,0,0,0);
            if (status != 0) throw new InvalidDataException("SOCKS request refused");
            return host;
        }

        internal static async Task Connect(Stream stream,string host)
        {
            if (!Allowed(host)) throw new InvalidDataException();
            await Write(stream,5,1,0);
            byte[] choice = await Read(stream,2);
            if (choice[0] != 5 || choice[1] != 0) throw new IOException("SOCKS method");
            byte[] wire = new byte[host.Length+7];
            wire[0] = 5; wire[1] = 1; wire[3] = 3; wire[4] = (byte)host.Length;
            Encoding.ASCII.GetBytes(host,0,host.Length,wire,5);
            wire[wire.Length-2] = 1; wire[wire.Length-1] = 187;
            await Write(stream,wire);
            byte[] reply = await Read(stream,4);
            if (reply[0] != 5 || reply[1] != 0 || reply[2] != 0)
                throw new IOException("SOCKS refused the connection");
            int length;
            switch (reply[3])
            {
                case 1: length = 4; break;
                case 4: length = 16; break;
                case 3: length = (await Read(stream,1))[0]; break;
                default: throw new InvalidDataException();
            }
            await Read(stream,length+2);
        }

        internal static async Task<byte[]> ClientRecord(Stream stream)
        {
            byte[] head = await Read(stream,5);
            int length = U16(head,3);
            if (head[0] != 22 || head[1] != 3 || length < 42 || length > 16384)
                throw new InvalidDataException();
            byte[] data = new byte[length+5];
            head.CopyTo(data,0);
            (await Read(stream,length)).CopyTo(data,5);
            return data;
        }

        internal static string Target(string request,byte[] record)
        {
            byte[] body = new byte[record.Length-5];
            Buffer.BlockCopy(record,5,body,0,body.Length);
            string name = ServerName(body);
            if (request != null && request != name) throw new InvalidDataException("SOCKS/SNI mismatch");
            return name;
        }

        internal static async Task SendHello(Stream output,byte[] record,bool compatibility)
        {
            if (!compatibility) { await Write(output,record); return; }
            int remaining = record.Length - 6;
            await Write(output,22,record[1],record[2],0,1,record[5]);
            await Task.Delay(20);
            byte[] second = new byte[remaining+5];
            second[0]=22; second[1]=record[1]; second[2]=record[2];
            second[3]=(byte)(remaining>>8); second[4]=(byte)remaining;
            Buffer.BlockCopy(record,6,second,5,remaining);
            await Write(output,second);
        }

        // Parse only the status of the synthetic HEAD request. This code is never
        // used on application traffic. Refuse a partial line rather than a false OK.
        static async Task<string> HttpLine(Stream stream)
        {
            var line=new StringBuilder();
            while(line.Length<512)
            {
                byte b=(await Read(stream,1))[0];
                if(b=='\r')
                {
                    if((await Read(stream,1))[0]=='\n') return line.ToString();
                    break;
                }
                if(b=='\n' || b==0) break;
                line.Append((char)b);
            }
            throw new InvalidDataException("Invalid HTTP line");
        }

        internal static async Task<int> ResponseStatus(Stream stream)
        {
            // A limited number of informational replies may precede the final response.
            for(int n=0;n<4;n++)
            {
                string line=await HttpLine(stream);
                if(line.Length<12 || !(line.StartsWith("HTTP/1.0 ",StringComparison.Ordinal) ||
                    line.StartsWith("HTTP/1.1 ",StringComparison.Ordinal)) || (line.Length>12 && line[12]!=' '))
                    throw new InvalidDataException("Invalid HTTP version or status");
                int code=0;
                for(int i=9;i<=11;i++)
                {
                    if(line[i]<'0' || line[i]>'9') throw new InvalidDataException("Invalid HTTP status");
                    code=10*code+(line[i]-'0');
                }
                if(code>=200 && code<=599) return code;
                if(code<100 || code==101 || code>599) throw new InvalidDataException("Invalid final HTTP status");
                for(int h=0;(await HttpLine(stream)).Length!=0;h++)
                    if(h>=16) throw new InvalidDataException("Too many interim headers");
            }
            throw new InvalidDataException("No final HTTP status");
        }

        internal static bool IsServerHello(byte[] bytes)
        {
            return bytes.Length >= 6 && bytes[0] == 22 && bytes[1] == 3 &&
                   U16(bytes,3) >= 1 && U16(bytes,3) <= 16384 && bytes[5] == 2;
        }
    }
}
