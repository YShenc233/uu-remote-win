using System;
using System.Diagnostics;
using System.Threading;

namespace UULink
{
    internal enum Phase { Local, Socks, Dns, Tcp, Hello, Response, Http, Service, Complete, Changed, Unknown }

    // One trace per request. A later failure on a different candidate must not
    // hide the furthest stage reached by this request.
    internal sealed class Diagnostics
    {
        internal const string Site="uuyc.163.com";
        internal static readonly string[] Hosts={
            Protocol.ProbeHost,"api-ipv4.nrd.nie.163.com","api-event.nrd.nie.163.com","api-dcdn.nrd.nie.163.com"
        };
        // Always keep the public website out of the API count.
        internal static string Target(int index)
        {
            return index==Hosts.Length?Site:Hosts[index];
        }
        internal static int CountPassed(ProbeResult[] results)
        {
            int passed=0;
            for(int i=0;i<Hosts.Length;i++) if(results[i].Ok) passed++;
            return passed;
        }
        internal static string Summary(ProbeResult[] results)
        {
            int passed=CountPassed(results);
            if (passed==Hosts.Length) return "四个 UU 接口可达";
            if (passed>0) return "部分接口可达  ·  "+passed+" / "+Hosts.Length;
            if (results[Hosts.Length].Ok) return "官网可达，UU 接口未通过";
            return results[0].Headline;
        }

        readonly Stopwatch timer = Stopwatch.StartNew();
        int stage;
        int candidates;
        int timedOut, closed, alert, unexpected;
        internal void ReplyTimeout() { Interlocked.Increment(ref timedOut); }
        internal void Closed() { Interlocked.Increment(ref closed); }
        internal void InvalidReply(byte[] prefix)
        {
            if(prefix.Length>=2 && prefix[0]==21 && prefix[1]==3)
                Interlocked.Increment(ref alert);
            else Interlocked.Increment(ref unexpected);
        }
        internal string Headline
        {
            get
            {
                Phase where=Stage;
                if(where==Phase.Hello)
                {
                    if(Volatile.Read(ref alert)!=0) return "收到 TLS 警报";
                    if(Volatile.Read(ref unexpected)!=0) return "握手回复格式异常";
                    if(Volatile.Read(ref timedOut)!=0 && Volatile.Read(ref closed)==0) return "TLS 握手等待超时";
                    if(Volatile.Read(ref closed)!=0 && Volatile.Read(ref timedOut)==0) return "TLS 握手中途断开";
                }
                return Reason(where);
            }
        }
        internal Phase Stage { get { return (Phase)Volatile.Read(ref stage); } }
        internal int Candidates { get { return Volatile.Read(ref candidates); } }
        internal long Elapsed { get { return timer.ElapsedMilliseconds; } }
        internal void Candidate()
        {
            Interlocked.Increment(ref candidates);
            Reach(Phase.Tcp);
        }
        internal void Reach(Phase value)
        {
            int old;
            do
            {
                old=Volatile.Read(ref stage);
                if (old>=(int)value) return;
            } while (Interlocked.CompareExchange(ref stage,(int)value,old)!=old);
        }
        internal static Phase HttpResult(int code)
        {
            if(code<200 || code>599) return Phase.Http;
            return code==407 || code==429 || code>=500 ? Phase.Service : Phase.Complete;
        }
        internal static string Reason(Phase stage)
        {
            switch (stage)
            {
                case Phase.Local: return "本机端口未响应";
                case Phase.Socks: return "SOCKS5 连接失败";
                case Phase.Dns: return "未解析到 UU 服务器地址";
                case Phase.Tcp: return "无法连接 UU 服务器";
                case Phase.Hello: return "UU 握手未收到有效回复";
                case Phase.Response: return "TLS 验证未完成";
                case Phase.Http: return "UU 接口未正常响应";
                case Phase.Service: return "UU 接口返回异常状态";
                case Phase.Complete: return "UU 服务器可达";
                case Phase.Changed: return "网络已变化，请重新检测";
                default: return "连接失败";
            }
        }
        internal static string Advice(Phase stage)
        {
            switch (stage)
            {
                case Phase.Local:
                case Phase.Socks: return "检查本机 17891 端口，确保只运行一个连接助手。";
                case Phase.Dns: return "没有可用的公开地址。请检查当前网络的 DNS 服务。";
                case Phase.Tcp: return "已获取地址，未连上 443 端口。请确认校园网可正常上网。";
                case Phase.Hello: return "已连接 443 端口，TLS 握手未完成。请稍后重试或联系网管。";
                case Phase.Response: return "请检查电脑时间和证书。请勿关闭证书校验。";
                case Phase.Http: return "已通过 TLS 验证，未收到有效 HTTP 响应。请稍后重试。";
                case Phase.Service: return "已收到 HTTP 回复。请记录状态码，稍后重新检测。";
                case Phase.Changed: return "已清除旧网络的结果，请在当前网络重新检测。";
                case Phase.Unknown: return "检测未完成。请重试并记录发生时间。";
                default: return "HTTP 404 也可能表示接口可达。请在 UU 中确认是否已上线。";
            }
        }
    }

    internal sealed class ProbeResult
    {
        internal readonly Phase Stage;
        internal readonly string Detail,Headline;
        internal readonly int Code;
        internal bool Ok { get { return Stage==Phase.Complete; } }
        internal ProbeResult(Diagnostics status,int code)
        {
            Stage=status.Stage;
            Code=code;
            Headline=status.Headline;
            string prefix=Ok ? "TLS OK  /  HTTP "+code : Stage==Phase.Service?"HTTP "+code+" 异常":Headline;
            Detail=prefix+"  ·  "+status.Candidates+" 个地址  ·  "+status.Elapsed+" ms";
        }
    }
}
