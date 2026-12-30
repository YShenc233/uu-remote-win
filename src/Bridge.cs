using System;
using System.IO;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UULink
{
    internal sealed class Bridge : IDisposable
    {
        internal const int Port = 17891;
        readonly TcpListener listener;
        readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        readonly SemaphoreSlim slots = new SemaphoreSlim(48,48);
        readonly Action<string> report;
        internal volatile int FallbackPort = 0;
        readonly object revision=new object();
        volatile NetworkState network;
        internal NetworkState CurrentNetwork { get { return network; } }
        internal event Action NetworkChanged;
        readonly Dictionary<int,Diagnostics> checks = new Dictionary<int,Diagnostics>();
        internal int BoundPort { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }

        internal Bridge(Action<string> status, int port = Port, NetworkState state=null)
        {
            report = status;
            network = state??new NetworkState();
            listener = new TcpListener(IPAddress.Loopback,port);
            listener.ExclusiveAddressUse = true;
        }

        internal void Start()
        {
            listener.Start(64);
            NetworkChange.NetworkAddressChanged+=ResetNetwork;
            NetworkChange.NetworkAvailabilityChanged+=ResetNetwork;
            Task.Run((Func<Task>)Listen);
        }

        void ResetNetwork(object sender,EventArgs args)
        {
            if (!shutdown.IsCancellationRequested) ReplaceNetwork(new NetworkState());
        }

        internal void ReplaceNetwork(NetworkState state)
        {
            NetworkState old;
            lock(revision)
            {
                if(shutdown.IsCancellationRequested || network==state) return;
                old=network;
                network=state;
            }
            // Discard pending DNS and connects. An established relay is independent
            // of this token and is left to the client and the OS.
            old.Expire();
            var changed=NetworkChanged;
            if(changed!=null) changed();
        }

        async Task Listen()
        {
            while (!shutdown.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = await listener.AcceptTcpClientAsync();
                    if (!slots.Wait(0)) { client.Close(); continue; }
                    Serve(client);
                    continue;
                }
                catch (Exception e)
                {
                    if (shutdown.IsCancellationRequested) return;
                    report("监听异常 · " + e.GetType().Name);
                }
                await Task.Delay(500);
            }
        }

        async void Serve(TcpClient client)
        {
            string host = "";
            bool forwarding = false, selfTest = false;
            NetworkState initial=network;
            Diagnostics trace = null;
            try
            {
                using (client)
                using (shutdown.Token.Register(client.Close))
                {
                    client.NoDelay = true;
                    NetworkStream local = client.GetStream();
                    byte[] hello;
                    using (var idle = new CancellationTokenSource(6000))
                    using (idle.Token.Register(client.Close))
                    {
                        string target = await Protocol.Accept(local);
                        // Probe registers its loopback port before sending the SOCKS greeting.
                        // Internal checks must never replace the last external client event.
                        int key=((IPEndPoint)client.Client.RemoteEndPoint).Port;
                        lock(checks) selfTest=checks.TryGetValue(key,out trace);
                        hello = await Protocol.ClientRecord(local);
                        host = Protocol.Target(target,hello);
                    }
                    if (trace==null) trace=new Diagnostics();
                    var routes = new Routes(host,hello,FallbackPort,initial,trace);
                    using (Route route = await routes.Select(shutdown.Token))
                    {
                        trace.Reach(Phase.Response);
                        if (!selfTest && initial==network)
                            report((route.Method == "direct" ? "直连" :
                                route.Method == "compat" ? "兼容" : "备用") + " · " + host);
                        await Protocol.Write(local,route.Prefix);
                        forwarding = true;
                        await Relay(client,route.Socket,shutdown.Token);
                    }
                }
            }
            catch (Exception e)
            {
                if (!selfTest && initial==network && !shutdown.IsCancellationRequested && !forwarding)
                    report(trace==null ? "请求未通过检查 · "+e.GetType().Name :
                        trace.Headline+" · "+host);
            }
            finally { slots.Release(); }
        }

        // A clean FIN in one direction does not end the response in the other.
        // Refresh a shared idle deadline for activity in either direction.
        static async Task Forward(NetworkStream source,NetworkStream destination,Socket target,
                                  CancellationTokenSource idle,int idleMs)
        {
            byte[] data=new byte[32768];
            for(;;)
            {
                int n=await source.ReadAsync(data,0,data.Length);
                if(n==0) break;
                idle.CancelAfter(idleMs);
                await destination.WriteAsync(data,0,n);
            }
            target.Shutdown(SocketShutdown.Send);
        }

        internal static async Task Relay(TcpClient client,TcpClient server,CancellationToken stop,int idleMs=300000)
        {
            var local=client.GetStream();
            var remote=server.GetStream();
            var left=client.Client;
            var right=server.Client;
            using(var idle=CancellationTokenSource.CreateLinkedTokenSource(stop))
            using(idle.Token.Register(client.Close))
            using(idle.Token.Register(server.Close))
            {
                idle.CancelAfter(idleMs);
                Task upload=Forward(local,remote,right,idle,idleMs);
                Task download=Forward(remote,local,left,idle,idleMs);
                Task first=await Task.WhenAny(upload,download);
                if(first.IsFaulted || first.IsCanceled) idle.Cancel();
                await Task.WhenAll(upload,download);
            }
        }

        public void Dispose()
        {
            NetworkChange.NetworkAddressChanged-=ResetNetwork;
            NetworkChange.NetworkAvailabilityChanged-=ResetNetwork;
            shutdown.Cancel();
            network.Expire();
            listener.Stop();
        }

        // This separate synthetic request tests the complete SOCKS + HTTPS path.
        // Never register a permissive certificate callback, including in tests.
        internal async Task<ProbeResult> Probe(string host=Protocol.ProbeHost)
        {
            if (!Protocol.Allowed(host)) throw new ArgumentException("Unsupported UU host");
            NetworkState stamp=network;
            var trace=new Diagnostics();
            int key=0;
            try
            {
                using (var client=new TcpClient())
                using (var limit=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token,stamp.Expiration))
                using (limit.Token.Register(client.Close))
                {
                    limit.CancelAfter(16000);
                    await client.ConnectAsync(IPAddress.Loopback,BoundPort);
                    key=((IPEndPoint)client.Client.LocalEndPoint).Port;
                    lock(checks) checks.Add(key,trace);
                    trace.Reach(Phase.Socks);
                    var stream=client.GetStream();
                    await Protocol.Connect(stream,host);
                    using (var tls=new SslStream(stream,false))
                    {
                        await tls.AuthenticateAsClientAsync(host,new X509CertificateCollection(),
                                                           SslProtocols.Tls12,false);
                        trace.Reach(Phase.Http);
                        var request = Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: " + host +
                                                              "\r\nConnection: close\r\n\r\n");
                        await Protocol.Write(tls,request);
                        int code=await Protocol.ResponseStatus(tls);
                        trace.Reach(stamp==network?Diagnostics.HttpResult(code):Phase.Changed);
                        return new ProbeResult(trace,code);
                    }
                }
            }
            catch(Exception e)
            {
                if (!Routes.Expected(e) && !(e is AuthenticationException)) throw;
                if (stamp!=network) trace.Reach(Phase.Changed);
                return new ProbeResult(trace,0);
            }
            finally
            {
                if (key!=0) lock(checks) checks.Remove(key);
            }
        }
    }
}
