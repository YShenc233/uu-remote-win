using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace UULink
{
    internal static class Updates
    {
        const string Releases="https://github.com/YShenc233/uu-remote-win/releases/";
        internal const string Page=Releases+"latest";
        const string Api="https://api.github.com/repos/YShenc233/uu-remote-win/releases/latest";
        internal static readonly Version Current=new Version(
            Assembly.GetExecutingAssembly().GetName().Version.ToString(3));

        [DataContract]
        sealed class Release
        {
            [DataMember(Name="tag_name",IsRequired=true)] public string Tag { get; set; }
            [DataMember(Name="draft",IsRequired=true)] public bool Draft { get; set; }
            [DataMember(Name="prerelease",IsRequired=true)] public bool Preview { get; set; }
        }

        internal static Version Parse(string tag)
        {
            Version v;
            if(tag==null || !Regex.IsMatch(tag,@"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
                !Version.TryParse(tag.Substring(1),out v)) throw new InvalidDataException();
            return v;
        }

        internal static Version ReadRelease(Stream stream)
        {
            var data=(Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
            if(data==null || data.Draft || data.Preview) throw new InvalidDataException();
            return Parse(data.Tag);
        }

        internal static Version ReadLocation(string location)
        {
            const string prefix=Releases+"tag/";
            if(location==null || !location.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return Parse(location.Substring(prefix.Length));
        }

        static HttpWebResponse Request(string url,string method)
        {
            var request=(HttpWebRequest)WebRequest.Create(url);
            request.Method=method;
            request.AllowAutoRedirect=false;
            request.UserAgent="UULink/"+Current;
            request.Timeout=6000;
            request.ReadWriteTimeout=6000;
            request.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            return (HttpWebResponse)request.GetResponse();
        }

        internal static Version Latest()
        {
            // Legacy .NET Framework defaults can omit TLS 1.2. Leave OS defaults untouched.
            if((int)ServicePointManager.SecurityProtocol!=0)
                ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            try
            {
                using(var response=Request(Api,"GET"))
                {
                    if(response.StatusCode!=HttpStatusCode.OK) throw new InvalidDataException();
                    using(var body=response.GetResponseStream()) return ReadRelease(body);
                }
            }
            catch(WebException)
            {
                // A public GitHub API quota can be exhausted on shared campus IPs.
                // Only read the tag from GitHub's own redirect. Never follow an arbitrary URL.
                using(var response=Request(Page,"HEAD"))
                    return ReadLocation(response.Headers["Location"]);
            }
        }
    }
}
