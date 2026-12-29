using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace UULink
{
    class Offline
    {
        const string Host = Protocol.ProbeHost;
        static int total;

        static void Check(bool ok, string test)
        {
            if (!ok) throw new Exception(test);
            Console.WriteLine("ok {0} - {1}",++total,test);
        }

        static byte[] Bytes(params byte[] b) { return b; }
        static byte[] Join(params byte[][] parts) { return parts.SelectMany(a=>a).ToArray(); }
        static byte[] Sized(byte[] b) { return Join(Bytes((byte)(b.Length/256),(byte)b.Length),b); }
        static byte[] Record(byte[] body) { return Join(Bytes(22,3,1),Sized(body)); }
        static byte[] Hello(string host)
        {
            byte[] entry = Join(Bytes(0),Sized(Encoding.ASCII.GetBytes(host)));
            byte[] extensions = Join(Bytes(0,0),Sized(Sized(entry)));
            byte[] data = Join(Bytes(3,3),new byte[32],Bytes(0,0,2,0,47,1,0),Sized(extensions));
            return Record(Join(Bytes(1,0),Sized(data)));
        }
        static void Reject(Action work,string description)
        {
            try { work(); }
            catch (InvalidDataException) { Check(true,description); return; }
            throw new Exception("Unexpected acceptance: "+description);
        }

        static async Task TestWire()
        {
            var data = Hello(Host);
            Check(Protocol.Target(Host,data)==Host,"valid SNI");
            Check(Protocol.Target(null,data)==Host,"numeric SOCKS target uses permitted SNI");
            Reject(()=>Protocol.Target("uu.163.com",data),"reject different SOCKS and TLS names");
            Reject(()=>Protocol.Target(null,Hello("notuu.163.com")),"unrelated SNI");
            Reject(()=>Protocol.Target(null,Join(data,Bytes(1,2))),"never replay trailing data");
            int bad = 0;
            var body = data.Skip(5).ToArray();
            for (int n=0;n<body.Length;n++)
            {
                byte[] cut=body.Take(n).ToArray();
                if (n>=4) cut[3]=(byte)(n-4);
                try { Protocol.ServerName(cut); }
                catch (InvalidDataException) { bad++; }
            }
            Check(bad==body.Length,"all truncated ClientHellos rejected safely");
            var split = new MemoryStream();
            await Protocol.SendHello(split,data,true);
            byte[] records=split.ToArray();
            Check(records[4]==1 && records[5]==data[5] && records[6]==22 &&
                records[10]==data.Length-6 && records.Skip(11).SequenceEqual(data.Skip(6)),
                "compatibility framing preserves every handshake byte");
            var plain = new MemoryStream();
            await Protocol.SendHello(plain,data,false);
            Check(plain.ToArray().SequenceEqual(data),"ordinary mode is byte-for-byte identical");
            Check(!Protocol.IsServerHello(Bytes(21,3,3,0,2,2)) &&
                  !Protocol.IsServerHello(Bytes(22,3,3,0,0,2)),"alert or empty record cannot win");
        }

        static void TestNames()
        {
            Check(Protocol.Allowed(Host),"UU API allowed");
            Check(new [] {"example.org","evilnrd.nie.163.com","uu.163.com.bad","x..uu.163.com",
                "-x.uu.163.com","localhost","a\0b.uu.163.com","163.com","127.0.0.1"}
                .All(x=>!Protocol.Allowed(x)),"reject other names and invalid labels");
            Check(new [] {"0.0.0.0","127.0.0.1","192.168.0.2","100.64.0.1","172.31.2.1",
                "10.0.0.5","169.254.169.254","224.0.0.1","255.255.255.255","::1","fe80::1",
                "fd00::1","::ffff:127.0.0.1","2001:db8::1"}.All(
                     x=>!Protocol.PublicIP(IPAddress.Parse(x))),"reject local, reserved and multicast destinations");
            Check(Protocol.PublicIP(IPAddress.Parse("1.1.1.1")) &&
                  Protocol.PublicIP(IPAddress.Parse("2606:4700:4700::1111")),"public v4 and v6");
            byte[] q=Resolver.Question(Host,1234);
            byte[] a=Bytes(192,12,0,1,0,1,0,0,0,30,0,4);
            byte[] response=Join(q,a,Bytes(127,0,0,1),a,Bytes(1,1,1,1));
            response[2]=129; response[3]=128; response[7]=2;
            var ips=Resolver.Answers(q,response);
            Check(ips.Length==1 && ips[0].ToString()=="1.1.1.1","TCP DNS excludes private answers");
            response[0]^=1;
            Reject(()=>Resolver.Answers(q,response),"DNS transaction ID checked");
            response[0]^=1; response[14]^=1;
            Reject(()=>Resolver.Answers(q,response),"DNS question checked");
        }

        static async Task Socks()
        {
            using (var b = new Bridge(ignore=>{},0))
            {
                b.Start();
                byte[][] requests = {
                    Bytes(5,1,0,1,127,0,0,1,1,187),
                    Join(Bytes(5,1,0,3,11),Encoding.ASCII.GetBytes("example.org"),Bytes(1,187)),
                    Join(Bytes(5,1,0,3,(byte)Host.Length),Encoding.ASCII.GetBytes(Host),Bytes(0,80)),
                    Bytes(5,3,0,1,0,0,0,0,0,0)
                };
                foreach (byte[] request in requests)
                {
                    using (var client=new TcpClient())
                    {
                        await client.ConnectAsync(IPAddress.Loopback,b.BoundPort);
                        var stream=client.GetStream();
                        await Protocol.Write(stream,Join(Bytes(5,1,0),request));
                        byte[] reply=await Protocol.Read(stream,12);
                        Check(reply[0]==5 && reply[1]==0 && reply[3]!=0,"SOCKS deny "+BitConverter.ToString(request,0,4));
                    }
                }
                using (var other = new Bridge(ignore=>{},b.BoundPort))
                {
                    bool blocked=false;
                    try { other.Start(); }
                    catch (SocketException) { blocked=true; }
                    Check(blocked,"second listener cannot take an occupied port");
                }
            }
        }

        // Every dial below is redirected to a loopback fixture. No external I/O.
        static async Task Race(string mode)
        {
            var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            int backupCalls = 0;
            byte[] hello=Hello(Host);
            var routes = new Routes(Host,hello,port);
            routes.Resolve = _=>Task.FromResult(new[]{IPAddress.Parse("1.1.1.1")});
            routes.TcpResolve = (name,token)=>Task.FromResult(new IPAddress[0]);
            var waiting = new List<TcpClient>();
            routes.Dial = async (ip,p,client) => {
                bool backup = p==port;
                if (backup) Interlocked.Increment(ref backupCalls);
                await client.ConnectAsync(IPAddress.Loopback,port);
                var remote = await listener.AcceptTcpClientAsync();
                lock(waiting) waiting.Add(remote);
                if (backup)
                {
                    // The fixture prepends the SOCKS method and connect replies.
                    await Protocol.Write(remote.GetStream(),5,0,5,0,0,1,0,0,0,0,0,0);
                }
                bool good = mode=="fallback" ? backup :
                    mode=="direct" ? !backup : !backup && waiting.Count==2;
                if (good) await Protocol.Write(remote.GetStream(),22,3,3,0,40,2);
                // Unresponsive direct sockets should not prevent fallback.
            };
            try
            {
                using (var cts = new CancellationTokenSource(4800))
                using (var answer = await routes.Select(cts.Token))
                {
                    Check(answer.Method==mode && Protocol.IsServerHello(answer.Prefix),
                          "choose "+mode+" after observing server response");
                    Check(backupCalls==(mode=="fallback"?1:0),"no unnecessary upstream for "+mode);
                }
            }
            finally
            {
                listener.Stop();
                lock(waiting) foreach (var item in waiting) item.Close();
            }
        }

        static async Task All()
        {
            TestNames();
            await TestWire();
            await Socks();
            await Race("direct");
            await Race("compat");
            await Race("fallback");
            await Race("direct");
        }

        public static int Main()
        {
            try
            {
                if (!All().Wait(20000)) throw new TimeoutException("Offline test timed out");
                Console.WriteLine("PASS: {0} offline checks",total);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
        }
    }
}
