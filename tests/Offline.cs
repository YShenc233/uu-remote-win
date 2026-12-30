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
            Console.WriteLine("ok {0} - {1}",Interlocked.Increment(ref total),test);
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
            // The reply must bind each returned address to the requested name.
            byte[] unrelated=Join(q,Bytes(3,98,97,100,0),a.Skip(2).ToArray(),Bytes(8,8,8,8));
            unrelated[2]=129;unrelated[3]=128;unrelated[7]=1;
            Check(Resolver.Answers(q,unrelated).Length==0,"drop unrelated public DNS records");
            byte[] many=Join(q,a,Bytes(1,1,1,1),a,Bytes(1,1,1,2),a,Bytes(1,1,1,3),a,Bytes(1,1,1,4));
            many[2]=129;many[3]=128;many[7]=4;
            Check(Resolver.Answers(q,many).Length==4,"retain candidates past the third answer");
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
            var state=new NetworkState(new[]{"system"});
            state.Query=(name,dns,stop)=>Task.FromResult(new Answer(new[]{IPAddress.Parse("1.1.1.1")},0));
            var routes = new Routes(Host,hello,port,state,new Diagnostics());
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

        static void TestDnsData()
        {
            var q=Resolver.Question(Host,17);
            var a=Bytes(192,12,0,1,0,1,0,0,0,60,0,4);
            var alias=Bytes(3,99,100,110,192,12);
            var reply=Join(q,alias,a.Skip(2).ToArray(),Bytes(1,1,1,1),
                           Bytes(192,12,0,5,0,1,0,0,0,24,0,6),alias);
            reply[2]=129;reply[3]=128;reply[7]=2;
            var resolved=Resolver.Parse(q,reply);
            Check(resolved.Addresses.Single().ToString()=="1.1.1.1" && resolved.Lifetime==24,
                "out-of-order CNAME binding and shortest TTL");
            var truncated=reply.Take(reply.Length-1).ToArray();
            Reject(()=>Resolver.Parse(q,truncated),"truncated DNS answer");
            reply[2]|=2;
            Reject(()=>Resolver.Parse(q,reply),"DNS TC not accepted");
            var cycle=Join(q,Bytes(192,12,0,5,0,1,0,0,0,30,0,2,192,12));
            cycle[2]=129;cycle[3]=128;cycle[7]=1;
            Reject(()=>Resolver.Parse(q,cycle),"CNAME loop rejected");
            cycle[q.Length+1]=(byte)q.Length;
            Reject(()=>Resolver.Parse(q,cycle),"recursive DNS compression pointer rejected");
            Check(NetworkState.SourcesFor(new[]{"8.8.8.8","127.0.0.1"}).SequenceEqual(new[]{"system","223.5.5.5"}),
                "off-campus adapter cannot introduce arbitrary TCP resolvers");
            Check(NetworkState.SourcesFor(new[]{"210.32.32.1","210.32.32.10","210.32.32.1"})
                .SequenceEqual(new[]{"system","210.32.32.1","210.32.32.10","223.5.5.5"}),
                "deduplicated HDU TCP resolvers when configured");
            Check(new Answer(new[]{IPAddress.Loopback,IPAddress.IPv6Loopback,IPAddress.Parse("198.18.1.1")},60).Addresses.Length==0,
                "local and fake-IP ranges cannot enter cache");
        }

        static async Task TestCache()
        {
            long now=0;
            int calls=0;
            var state=new NetworkState(new[]{"system","second"});
            state.Now=()=>now;
            var first=new TaskCompletionSource<Answer>();
            state.Query=(h,d,t)=>{calls++;return first.Task;};
            var requests=Enumerable.Range(0,25).Select(_=>state.Lookup(Host,"system")).ToArray();
            var ip=IPAddress.Parse("1.1.1.1");
            first.SetResult(new Answer(new[]{ip},30));
            await Task.WhenAll(requests);
            Check(calls==1,"concurrent callers share a pending lookup");
            now=29999;await state.Lookup(Host,"system");
            Check(calls==1,"cache hit before TTL");
            now++;await state.Lookup(Host,"system");
            Check(calls==2,"expire exactly on TTL");
            await state.Lookup(Host,"second");
            Check(calls==3,"secondary has independent cache");
            state.Remember(Host,ip,"compat");
            Check(state.Preference(Host,ip)=="compat" && state.Preference("other.uu.163.com",ip)=="",
                "remember successful mode for same hostname only");
            state.Remember(Host,ip,null);
            Check(state.Preference(Host,ip)=="later","temporary cooldown");
            now+=30001;
            Check(state.Preference(Host,ip)=="","allow recovery");
            state.Query=(h,d,t)=>{calls++;throw new IOException("test failure");};
            await state.Lookup(Host,"system");await state.Lookup(Host,"system");
            Check(calls==5,"DNS errors do not poison cache");
            state.Query=(h,d,t)=>{calls++;return Task.FromResult(new Answer(new[]{ip},0));};
            await state.Lookup(Host,"system");await state.Lookup(Host,"system");
            Check(calls==7,"zero TTL not retained");
            bool refused=false;
            try { await state.Lookup("other.example","system"); } catch(ArgumentException){refused=true;}
            Check(refused && calls==7,"unrelated names never queried");
        }

        static async Task TestFailover()
        {
            var ip=IPAddress.Parse("1.1.1.1");
            var good=IPAddress.Parse("1.0.0.1");
            var state=new NetworkState(new[]{"system","second"});
            var trace=new Diagnostics();
            var routes=new Routes(Host,Hello(Host),0,state,trace);
            state.Query=(h,d,t)=>Task.FromResult(new Answer(d=="system"?new[]{ip}:new[]{ip,good},60));
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            var waiting=new List<TcpClient>();
            int attempts=0;
            routes.Dial=async (addr,p,c)=>{
                Interlocked.Increment(ref attempts);
                await c.ConnectAsync(IPAddress.Loopback,port);
                TcpClient remote=await listener.AcceptTcpClientAsync();
                lock(waiting) waiting.Add(remote);
                // Primary accepts TCP and hangs. A different answer must still be tried.
                if(addr.Equals(good)) await Protocol.Write(remote.GetStream(),22,3,3,0,40,2);
            };
            try
            {
                using(var answer=await routes.Select(CancellationToken.None))
                    Check(answer.Method=="direct" && trace.Candidates==2,
                        "secondary resolves an alternate when first TLS handshake stalls");
                Check(state.Preference(Host,ip)!="later" && attempts<=3,
                    "duplicates skipped, cancelled candidate not blacklisted");
            }
            finally
            {
                listener.Stop();
                lock(waiting) foreach(var c in waiting) c.Close();
            }
        }

        // All public-looking addresses here are identifiers. Every successful TCP
        // connection is made to our own loopback server; the rest fail in memory.
        static async Task ManyAnswers()
        {
            var state=new NetworkState(new[]{"system"});
            var ips=Enumerable.Range(1,4).Select(n=>IPAddress.Parse("1.1.1."+n)).ToArray();
            state.Query=(h,d,t)=>Task.FromResult(new Answer(ips,60));
            var trace=new Diagnostics();
            var routes=new Routes(Host,Hello(Host),0,state,trace);
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            TcpClient accepted=null;
            routes.Dial=async (addr,p,c)=>{
                if(!addr.Equals(ips[3])) throw new SocketException((int)SocketError.ConnectionRefused);
                await c.ConnectAsync(IPAddress.Loopback,port);
                accepted=await listener.AcceptTcpClientAsync();
                await Protocol.Write(accepted.GetStream(),22,3,3,0,40,2);
            };
            try
            {
                using(var answer=await routes.Select(CancellationToken.None))
                    Check(answer.Method=="direct" && trace.Candidates==4,"fourth address can recover after three refusals");
                for(int i=0;i<100 && state.Capacity.CurrentCount!=24;i++) await Task.Delay(10);
                Check(state.Capacity.CurrentCount==24,"winning and cancelled attempts release all capacity");
                Check(state.Preference(Host,ips[3])=="direct","successful answer preferred on next connection");
            }
            finally
            {
                listener.Stop();
                if(accepted!=null) accepted.Close();
            }
        }

        static async Task ReplyFailure(string kind)
        {
            var state=new NetworkState(new[]{"system"});
            var ip=IPAddress.Parse("1.1.1.1");
            state.Query=(h,d,t)=>Task.FromResult(new Answer(new[]{ip},30));
            var trace=new Diagnostics();
            var routes=new Routes(Host,Hello(Host),0,state,trace);
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            var clients=new List<TcpClient>();
            routes.Dial=async (addr,p,c)=>{
                await c.ConnectAsync(IPAddress.Loopback,port);
                var peer=await listener.AcceptTcpClientAsync();
                lock(clients) clients.Add(peer);
                if(kind=="alert") await Protocol.Write(peer.GetStream(),21,3,3,0,2,2,40);
                if(kind=="other") await Protocol.Write(peer.GetStream(),72,84,84,80,47,49);
                if(kind=="closed") peer.Close();
            };
            try
            {
                using(await routes.Select(CancellationToken.None)) throw new Exception("invalid reply accepted");
            }
            catch(IOException)
            {
                string expected=kind=="alert"?"警报":kind=="other"?"格式异常":kind=="closed"?"中途断开":"超时";
                Check(trace.Stage==Phase.Hello && trace.Headline.Contains(expected),"TLS failure detail "+kind);
                Check(state.Capacity.CurrentCount==24 && state.Preference(Host,ip)=="later","failed attempts release slots and cool down "+kind);
            }
            finally
            {
                listener.Stop();
                lock(clients) foreach(var c in clients) c.Close();
            }
        }

        static async Task TestFailureStages()
        {
            var state=new NetworkState(new[]{"system"});
            var ip=IPAddress.Parse("1.1.1.1");
            state.Query=(h,d,t)=>Task.FromResult(new Answer(new IPAddress[0],0));
            var trace=new Diagnostics();
            var routes=new Routes(Host,Hello(Host),0,state,trace);
            try { using(await routes.Select(CancellationToken.None)) throw new Exception("unexpected route"); }
            catch(IOException) { Check(trace.Stage==Phase.Dns,"no usable DNS answers"); }
            state.Query=(h,d,t)=>Task.FromResult(new Answer(new[]{ip},0));
            trace=new Diagnostics();
            routes=new Routes(Host,Hello(Host),0,state,trace);
            routes.Dial=(addr,port,c)=>{throw new SocketException((int)SocketError.ConnectionRefused);};
            try { using(await routes.Select(CancellationToken.None)) throw new Exception("unexpected route"); }
            catch(IOException) { Check(trace.Stage==Phase.Tcp && trace.Candidates==1,"TCP refusal classified correctly"); }
            Check(state.Preference(Host,ip)=="later","cooldown only after both attempts fail");
            trace.Reach(Phase.Hello);trace.Reach(Phase.Tcp);
            Check(trace.Stage==Phase.Hello,"subsequent TCP failure cannot mask earlier TLS failure");
            using (var cancel=new CancellationTokenSource())
            {
                cancel.Cancel();
                try { using(await routes.Select(cancel.Token)) throw new Exception("cancelled route succeeded"); }
                catch(OperationCanceledException) { Check(true,"cancelled request stops promptly"); }
            }
        }

        static async Task HttpReplies()
        {
            foreach(string line in new[]{"HTTP/1.1 404 Not Found\r\n","HTTP/1.0 200 OK\r\n",
                "HTTP/1.1 103 Early Hints\r\nX: hint\r\n\r\nHTTP/1.1 200 OK\r\n"})
            {
                int status=await Protocol.ResponseStatus(new MemoryStream(Encoding.ASCII.GetBytes(line)));
                Check(status==(line.Contains("404")?404:200),"accept final HTTP response "+status);
            }
            foreach(string line in new[]{"HTTP/1.foo 200 OK\r\n","HTTP/1.1 0200 OK\r\n","HTTP/1.1 0 OK\r\n",
                "HTTP/1.1 101 Switching Protocols\r\n\r\n","HTTP/1.1 200", "HTTP/1.1 200 "+new String('x',520)+"\r\n"})
            {
                try
                {
                    await Protocol.ResponseStatus(new MemoryStream(Encoding.ASCII.GetBytes(line)));
                    throw new Exception("invalid HTTP status accepted");
                }
                catch(Exception e)
                {
                    if(!(e is InvalidDataException || e is EndOfStreamException)) throw;
                    Check(true,"reject invalid, incomplete or oversized status");
                }
            }
            Check(Diagnostics.HttpResult(404)==Phase.Complete && Diagnostics.HttpResult(503)==Phase.Service &&
                Diagnostics.HttpResult(429)==Phase.Service,"HTTP service errors do not turn the indicator green");
        }

        static async Task TestRelay(bool idle)
        {
            var endpoint=new TcpListener(IPAddress.Loopback,0);
            endpoint.Start();
            int port=((IPEndPoint)endpoint.LocalEndpoint).Port;
            try
            {
                using(var app=new TcpClient())
                using(var remote=new TcpClient())
                using(var timeout=new CancellationTokenSource(4000))
                {
                    await app.ConnectAsync(IPAddress.Loopback,port);
                    await remote.ConnectAsync(IPAddress.Loopback,port);
                    using(var localSide=await endpoint.AcceptTcpClientAsync())
                    using(var farSide=await endpoint.AcceptTcpClientAsync())
                    {
                        var relay=Bridge.Relay(localSide,farSide,timeout.Token,idle?180:2500);
                        if(idle)
                        {
                            try { await relay; }
                            catch(Exception e) { if(!Routes.Expected(e)) throw; }
                            Check(!timeout.IsCancellationRequested,"idle sockets release promptly");
                            return;
                        }
                        NetworkStream input=app.GetStream(),output=remote.GetStream();
                        byte[] request=Encoding.ASCII.GetBytes("request");
                        byte[] response=Enumerable.Range(0,80000).Select(x=>(byte)(x%251)).ToArray();
                        await Protocol.Write(input,request);
                        app.Client.Shutdown(SocketShutdown.Send);
                        using(var bytes=new MemoryStream())
                        {
                            await output.CopyToAsync(bytes);
                            Check(bytes.ToArray().SequenceEqual(request),"relay forwards all bytes then request EOF");
                        }
                        Check(!relay.IsCompleted,"receiving an EOF preserves the other direction");
                        await Protocol.Write(output,response);
                        remote.Client.Shutdown(SocketShutdown.Send);
                        using(var bytes=new MemoryStream())
                        {
                            await input.CopyToAsync(bytes);
                            Check(bytes.ToArray().SequenceEqual(response),"late response across several buffers survives a half-close");
                        }
                        await relay;
                        Check(!timeout.IsCancellationRequested,"both directions finish gracefully");
                    }
                }
            }
            finally { endpoint.Stop(); }
        }

        static async Task ConcurrentProbes()
        {
            // Recreate overlapping UI probes through the real loopback SOCKS server.
            // Every resolver in this fixture returns no address. External dials are impossible.
            var state=new NetworkState(new[]{"system"});
            var pending=new TaskCompletionSource<Answer>();
            int calls=0;
            state.Query=(h,src,token)=>{
                if(h==Host){Interlocked.Increment(ref calls);return pending.Task;}
                return Task.FromResult(new Answer(new IPAddress[0],0));
            };
            int reports=0;
            using(var bridge=new Bridge(message=>Interlocked.Increment(ref reports),0,state))
            {
                bridge.Start();
                Task<ProbeResult> older=bridge.Probe();
                Task<ProbeResult> second=bridge.Probe(Diagnostics.Hosts[1]);
                var failed=await second;
                Check(failed.Stage==Phase.Dns && !failed.Ok,"lookup failure attributed to correct live probe");
                for(int i=0;i<80 && Volatile.Read(ref calls)==0;i++) await Task.Delay(20);
                Check(Volatile.Read(ref calls)==1 && !older.IsCompleted,"overlapping probes stay independent");
                int changes=0;
                bridge.NetworkChanged+=()=>changes++;
                var fresh=new NetworkState(new[]{"system"});
                fresh.Query=(h,src,token)=>Task.FromResult(new Answer(new IPAddress[0],0));
                bridge.ReplaceNetwork(fresh);
                bool interrupted=await Task.WhenAny(older,Task.Delay(750))==older;
                pending.SetResult(new Answer(new IPAddress[0],0));
                Check((await older).Stage==Phase.Changed && changes==1,"discard a stale probe on address change");
                Check(interrupted,"a changed network does not wait for a stuck resolver");
                var results=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>bridge.Probe()));
                Check(results.All(r=>r.Stage==Phase.Dns) && calls==1,"repeat after network switch uses only fresh state");
                Check(Volatile.Read(ref reports)==0,"internal probes never overwrite the client connection record");
                using(var app=new TcpClient())
                {
                    await app.ConnectAsync(IPAddress.Loopback,bridge.BoundPort);
                    var stream=app.GetStream();
                    await Protocol.Connect(stream,Host);
                    await Protocol.Write(stream,Hello(Host));
                    for (int i=0;i<80 && Volatile.Read(ref reports)==0;i++) await Task.Delay(20);
                    Check(Volatile.Read(ref reports)==1,"report one real loopback client failure");
                }
            }
        }

        static async Task All()
        {
            TestNames();
            TestDnsData();
            await TestRelay(false);
            await TestRelay(true);
            await HttpReplies();
            await TestCache();
            await TestFailover();
            await ManyAnswers();
            await Task.WhenAll(ReplyFailure("alert"),ReplyFailure("other"),ReplyFailure("closed"),ReplyFailure("timeout"));
            await TestFailureStages();
            await ConcurrentProbes();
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
