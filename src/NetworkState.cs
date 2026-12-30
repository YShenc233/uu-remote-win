using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace UULink
{
    // One instance per listener. A network change creates a fresh instance for new connections.
    internal sealed class NetworkState
    {
        sealed class CacheEntry
        {
            internal Task<Answer> Lookup;
            internal long Expires = long.MaxValue;
        }
        sealed class Health
        {
            internal long Until;
            internal string Method;
        }

        readonly object gate = new object();
        readonly CancellationTokenSource expired = new CancellationTokenSource();
        internal CancellationToken Expiration { get { return expired.Token; } }
        internal void Expire() { expired.Cancel(); }
        readonly Dictionary<string,CacheEntry> cache = new Dictionary<string,CacheEntry>();
        readonly Dictionary<string,Health> history = new Dictionary<string,Health>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        // At most 24 candidate pairs across the listener, even during a reconnect burst.
        internal readonly SemaphoreSlim Capacity = new SemaphoreSlim(24,24);
        internal readonly string[] Sources;
        internal Func<long> Now;
        internal Func<string,string,CancellationToken,Task<Answer>> Query = Resolver.ResolveAsync;

        internal static string[] SourcesFor(IEnumerable<string> configured)
        {
            var result=new List<string>{"system"};
            foreach (string dns in configured)
                if ((dns=="210.32.32.1" || dns=="210.32.32.10") && !result.Contains(dns))
                    result.Add(dns);
            result.Add("223.5.5.5");
            return result.ToArray();
        }

        static string[] ActiveResolvers()
        {
            try
            {
                var servers = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
                    .SelectMany(n=>n.GetIPProperties().DnsAddresses)
                    .Select(a=>a.ToString());
                return SourcesFor(servers);
            }
            catch (NetworkInformationException) { return SourcesFor(new string[0]); }
        }

        internal NetworkState(string[] sources=null)
        {
            Sources=sources??ActiveResolvers();
            Now=()=>clock.ElapsedMilliseconds;
        }

        // Share concurrent lookups, but never let a single cancelled caller cancel another one.
        // Failed lookups leave no negative cache. The OS owns its own DNS cache.
        internal Task<Answer> Lookup(string host, string server)
        {
            if (!Protocol.Allowed(host) || !Sources.Contains(server)) throw new ArgumentException();
            Expiration.ThrowIfCancellationRequested();
            string key=host+"@"+server;
            lock(gate)
            {
                CacheEntry entry;
                if (cache.TryGetValue(key,out entry) && entry.Expires>Now()) return entry.Lookup;
                if (cache.Count>=128)
                {
                    string oldest=cache.OrderBy(x=>x.Value.Expires).First().Key;
                    cache.Remove(oldest);
                }
                entry=new CacheEntry();
                cache[key]=entry;
                entry.Lookup=Fetch(host,server,entry);
                return entry.Lookup;
            }
        }

        async Task<Answer> Fetch(string host, string server, CacheEntry entry)
        {
            int ttl=0;
            try
            {
                using (var timeout=CancellationTokenSource.CreateLinkedTokenSource(Expiration))
                {
                    timeout.CancelAfter(2500);
                    timeout.Token.ThrowIfCancellationRequested();
                    Answer answer=await Query(host,server,timeout.Token).ConfigureAwait(false);
                    if (answer.Addresses.Length!=0) ttl=answer.Lifetime;
                    return answer;
                }
            }
            catch(Exception e)
            {
                if (!Routes.Expected(e)) throw;
                return new Answer(new IPAddress[0],0);
            }
            finally { lock(gate) entry.Expires=Now()+1000L*ttl; }
        }

        // A null method is a temporary failure. A slow loser cancelled by another
        // successful path is not a failure. Never retain an address past DNS expiry.
        internal void Remember(string host, IPAddress ip, string method)
        {
            lock(gate)
            {
                string key=host+"@"+ip;
                if (history.Count>=256 && !history.ContainsKey(key))
                    history.Remove(history.OrderBy(x=>x.Value.Until).First().Key);
                history[key]=new Health { Method=method, Until=Now()+(method==null?30000:120000) };
            }
        }

        internal string Preference(string host,IPAddress ip)
        {
            lock(gate)
            {
                Health item;
                if (!history.TryGetValue(host+"@"+ip,out item) || item.Until<=Now()) return "";
                return item.Method??"later";
            }
        }
    }
}
