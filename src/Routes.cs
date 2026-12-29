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
        internal Func<string,Task<IPAddress[]>> Resolve = Resolver.SystemLookup;
        internal Func<string,CancellationToken,Task<IPAddress[]>> TcpResolve = Resolver.TcpLookup;
        internal Func<IPAddress,int,TcpClient,Task> Dial = (ip,port,c) => c.ConnectAsync(ip,port);

        internal Routes(string name, byte[] record, int port)
        {
            if (!Protocol.Allowed(name) || port < 0 || port > 65535 || port == Bridge.Port)
                throw new ArgumentException();
            host = name;
            hello = record;
            fallback = port;
        }

        internal async Task<Route> Select(CancellationToken shutdown)
        {
            using (var race = CancellationTokenSource.CreateLinkedTokenSource(shutdown))
            {
                race.CancelAfter(8500);
                using (race.Token.Register(() => winner.TrySetCanceled()))
                {
                    var jobs = new List<Task> { Direct(false,race.Token), Direct(true,race.Token) };
                    if (fallback != 0) jobs.Add(LocalBackup(race.Token));
                    Task all = Task.WhenAll(jobs);
                    try
                    {
                        if (await Task.WhenAny(winner.Task,all) == all && !winner.Task.IsCompleted)
                            throw new IOException("No route returned a TLS ServerHello");
                        return await winner.Task;
                    }
                    finally
                    {
                        race.Cancel();
                    }
                }
            }
        }

        async Task Direct(bool secondary, CancellationToken cancel)
        {
            try
            {
                if (secondary) await Task.Delay(350,cancel);
                IPAddress[] addresses = secondary ? await TcpResolve(host,cancel) : await Resolve(host);
                var jobs = new List<Task>();
                foreach (IPAddress ip in addresses.Take(3))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!Protocol.PublicIP(ip)) continue;
                    lock (started) { if (!started.Add(ip)) continue; }
                    jobs.Add(Attempt(ip,443,"direct",0,cancel));
                    jobs.Add(Attempt(ip,443,"compat",secondary ? 80 : 420,cancel));
                }
                await Task.WhenAll(jobs);
            }
            catch (Exception e) { if (!Expected(e)) throw; }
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
                        await Protocol.SendHello(stream,hello,mode == "compat");
                        prefix = await Protocol.Read(stream,6);
                        if (!Protocol.IsServerHello(prefix)) return;
                    }
                    deadline.Token.ThrowIfCancellationRequested();
                }
                if (winner.TrySetResult(new Route { Socket=socket, Prefix=prefix, Method=mode }))
                    socket = null;
            }
            catch (Exception e) { if (!Expected(e)) throw; }
            finally { if (socket != null) socket.Close(); }
        }
    }
}
