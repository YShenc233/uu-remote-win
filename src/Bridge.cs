using System;
using System.IO;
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
        internal int BoundPort { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }

        internal Bridge(Action<string> status, int port = Port)
        {
            report = status;
            listener = new TcpListener(IPAddress.Loopback,port);
            listener.ExclusiveAddressUse = true;
        }

        internal void Start()
        {
            listener.Start(64);
            Task.Run((Func<Task>)Listen);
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
            bool forwarding = false;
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
                        hello = await Protocol.ClientRecord(local);
                        host = Protocol.Target(target,hello);
                    }
                    var routes = new Routes(host,hello,FallbackPort);
                    using (Route route = await routes.Select(shutdown.Token))
                    {
                        NetworkStream remote = route.Socket.GetStream();
                        report((route.Method == "direct" ? "直连" :
                                route.Method == "compat" ? "兼容" : "备用") + " · " + host);
                        await Protocol.Write(local,route.Prefix);
                        forwarding = true;
                        Task upload = local.CopyToAsync(remote,32768);
                        Task download = remote.CopyToAsync(local,32768);
                        await Task.WhenAny(upload,download);
                        client.Close();
                        route.Socket.Close();
                        await Task.WhenAll(upload,download);
                    }
                }
            }
            catch (Exception e)
            {
                if (!shutdown.IsCancellationRequested && !forwarding)
                    report((host.Length == 0 ? "请求未通过检查" : "连接失败 · " + host)
                        + " / " + e.GetType().Name);
            }
            finally { slots.Release(); }
        }

        public void Dispose()
        {
            shutdown.Cancel();
            listener.Stop();
        }

        // This separate synthetic request tests the complete SOCKS + HTTPS path.
        // Never register a permissive certificate callback, including in tests.
        internal static async Task<string> Probe(int port)
        {
            const string host = Protocol.ProbeHost;
            using (var client = new TcpClient())
            using (var limit = new CancellationTokenSource(16000))
            using (limit.Token.Register(client.Close))
            {
                await client.ConnectAsync(IPAddress.Loopback,port);
                var stream = client.GetStream();
                await Protocol.Connect(stream,host);
                using (var tls = new SslStream(stream,false))
                {
                    await tls.AuthenticateAsClientAsync(host,new X509CertificateCollection(),
                                                       SslProtocols.Tls12,false);
                    var request = Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: " + host +
                                                          "\r\nConnection: close\r\n\r\n");
                    await Protocol.Write(tls,request);
                    var line = new StringBuilder();
                    while (line.Length < 512)
                    {
                        byte b = (await Protocol.Read(tls,1))[0];
                        if (b == 10) break;
                        line.Append((char)b);
                    }
                    string[] parts = line.ToString().Split(' ');
                    int code;
                    if (!parts[0].StartsWith("HTTP/1.",StringComparison.Ordinal) ||
                        parts.Length < 2 || !Int32.TryParse(parts[1],out code) || code < 100 || code > 599)
                        throw new InvalidDataException("Invalid HTTP status");
                    return "TLS OK  /  HTTP " + code;
                }
            }
        }
    }
}
