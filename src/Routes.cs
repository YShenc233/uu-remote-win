using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace UULink
{
    internal sealed class Route : IDisposable
    {
        internal TcpClient Socket;
        internal byte[] Prefix;
        internal string Method;
        public void Dispose() { Socket.Close(); }
    }

    // Each SOCKS request has its own short race. A successful TCP connect alone
    // does not win. We must see a TLS ServerHello. UU verifies the certificate.
    internal sealed class Routes
    {
        readonly string host;
        readonly byte[] hello;
        readonly int fallback;
        readonly TaskCompletionSource<Route> winner =
            new TaskCompletionSource<Route>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly HashSet<IPAddress> started = new HashSet<IPAddress>();
        readonly NetworkState network;
        readonly Diagnostics status;
        internal Func<IPAddress,int,TcpClient,Task> Dial = (ip,port,c) => c.ConnectAsync(ip,port);

        internal Routes(string name, byte[] record, int port, NetworkState state, Diagnostics trace)
        {
            if (!Protocol.Allowed(name) || port < 0 || port > 65535 || port == Bridge.Port)
                throw new ArgumentException();
            host = name;
            hello = record;
            fallback = port;
            network = state;
            status = trace;
            trace.Reach(Phase.Dns);
        }

        internal async Task<Route> Select(CancellationToken shutdown)
        {
            using (var race = CancellationTokenSource.CreateLinkedTokenSource(shutdown,network.Expiration))
            {
                race.CancelAfter(10500);
                using (race.Token.Register(() => winner.TrySetCanceled()))
                {
                    var jobs = new List<Task>();
                    for(int i=0;i<network.Sources.Length;i++)
                        jobs.Add(Direct(network.Sources[i],i,race.Token));
                    if (fallback != 0) jobs.Add(LocalBackup(race.Token));
                    Task all = Task.WhenAll(jobs);
                    try
                    {
                        if (await Task.WhenAny(winner.Task,all) == all)
                        {
                            await all;
                            if (!winner.Task.IsCompleted) throw new IOException(status.Headline);
                        }
                        return await winner.Task;
                    }
                    finally
                    {
                        race.Cancel();
                    }
                }
            }
        }

        async Task Direct(string source,int index,CancellationToken cancel)
        {
            try
            {
                // Avoid unnecessary secondary queries on an ordinary healthy connection.
                if (index>0) await Task.Delay(index*250,cancel);
                cancel.ThrowIfCancellationRequested();
                Answer answer=await network.Lookup(host,source);
                var jobs=new List<Task>();
                var choices=answer.Addresses.Select(ip=>new { Ip=ip, Prior=network.Preference(host,ip) })
                    .OrderBy(c=>c.Prior=="later"?2:c.Prior==""?1:0).ToArray();
                bool allCooling=choices.All(c=>c.Prior=="later");
                int position=0;
                foreach (var c in choices)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!Protocol.PublicIP(c.Ip)) continue;
                    lock (started) { if (!started.Add(c.Ip)) continue; }
                    // A cooldown should not postpone every path if there is no fresh answer.
                    jobs.Add(Candidate(c.Ip,allCooling?"":c.Prior,position++,cancel));
                }
                await Task.WhenAll(jobs);
            }
            catch (Exception e) { if (!Expected(e)) throw; }
        }

        async Task Candidate(IPAddress ip,string prior,int position,CancellationToken cancel)
        {
            // Stagger instead of starting every address at once. A recently failed
            // address remains a last resort if it is the only one returned.
            int delay=(prior=="later"?1300:0)+position*160;
            if (delay!=0) await Task.Delay(delay,cancel);
            await network.Capacity.WaitAsync(cancel);
            try
            {
                cancel.ThrowIfCancellationRequested();
                status.Candidate();
                bool preferCompat=prior=="compat";
                await Task.WhenAll(Attempt(ip,443,preferCompat?"compat":"direct",0,cancel),
                                   Attempt(ip,443,preferCompat?"direct":"compat",390,cancel));
                if (!cancel.IsCancellationRequested && !winner.Task.IsCompleted)
                    network.Remember(host,ip,null);
            }
            finally { network.Capacity.Release(); }
        }

        async Task LocalBackup(CancellationToken cancel)
        {
            // Never touch the local upstream on an ordinarily working connection.
            await Attempt(IPAddress.Loopback,fallback,"fallback",1200,cancel);
            if (!cancel.IsCancellationRequested && !winner.Task.IsCompleted)
                await Attempt(IPAddress.Loopback,fallback,"fallback",200,cancel);
        }

        internal static bool Expected(Exception e)
        {
            return e is OperationCanceledException || e is IOException ||
                e is SocketException || e is ObjectDisposedException ||
                e is InvalidDataException || e is InvalidOperationException;
        }

        async Task Attempt(IPAddress ip, int port, string mode, int wait, CancellationToken cancel)
        {
            TcpClient socket = null;
            try
            {
                if (wait != 0) await Task.Delay(wait,cancel);
                cancel.ThrowIfCancellationRequested();
                socket = new TcpClient(ip.AddressFamily) { NoDelay = true };
                byte[] prefix;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    deadline.CancelAfter(mode == "fallback" ? 3250 : 3500);
                    using (deadline.Token.Register(socket.Close))
                    {
                        await Dial(ip,port,socket);
                        NetworkStream stream = socket.GetStream();
                        if (mode == "fallback") await Protocol.Connect(stream,host);
                        status.Reach(Phase.Hello);
                        try
                        {
                            await Protocol.SendHello(stream,hello,mode == "compat");
                            prefix = await Protocol.Read(stream,6);
                            if (!Protocol.IsServerHello(prefix)) { status.InvalidReply(prefix); return; }
                        }
                        catch(Exception e)
                        {
                            if (!cancel.IsCancellationRequested && Expected(e))
                            {
                                if (deadline.IsCancellationRequested) status.ReplyTimeout();
                                else status.Closed();
                            }
                            throw;
                        }
                    }
                    deadline.Token.ThrowIfCancellationRequested();
                }
                if (winner.TrySetResult(new Route { Socket=socket, Prefix=prefix, Method=mode }))
                {
                    socket = null;
                    if (mode!="fallback") network.Remember(host,ip,mode);
                }
            }
            catch (Exception e) { if (!Expected(e)) throw; }
            finally { if (socket != null) socket.Close(); }
        }
    }
}
