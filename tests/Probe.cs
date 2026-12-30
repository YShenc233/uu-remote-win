using System;
using System.Text;
using System.Threading.Tasks;

namespace UULink
{
    class ProbeTool
    {
        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            int backup = 0;
            bool all=args.Length==1 && args[0]=="--all";
            if (args.Length > 1 || !all && args.Length == 1 &&
                (!Int32.TryParse(args[0],out backup) || backup < 0 ||
                 backup > 65535 || backup == Bridge.Port))
            {
                Console.Error.WriteLine("Usage: Probe.exe [--all | local-socks-port]");
                return 2;
            }
            try
            {
                using (Bridge test = new Bridge(Console.WriteLine,0))
                {
                    test.FallbackPort = backup;
                    test.Start();
                    var tasks=new Task<ProbeResult>[all?Diagnostics.Hosts.Length+1:1];
                    for (int i=0;i<tasks.Length;i++) tasks[i]=test.Probe(Diagnostics.Target(i));
                    var results=Task.WhenAll(tasks).GetAwaiter().GetResult();
                    for(int i=0;i<results.Length;i++)
                        Console.WriteLine("{0}: {1}",Diagnostics.Target(i),results[i].Detail);
                    if(!all) return results[0].Ok?0:1;
                    Console.WriteLine(Diagnostics.Summary(results));
                    return Diagnostics.CountPassed(results)==Diagnostics.Hosts.Length?0:1;
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
                return 1;
            }
        }
    }
}
