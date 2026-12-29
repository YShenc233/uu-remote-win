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
            if (args.Length > 1 || args.Length == 1 &&
                (!Int32.TryParse(args[0],out backup) || backup < 0 ||
                 backup > 65535 || backup == Bridge.Port))
            {
                Console.Error.WriteLine("Usage: Probe.exe [local-socks-port]");
                return 2;
            }
            try
            {
                using (Bridge test = new Bridge(Console.WriteLine,0))
                {
                    test.FallbackPort = backup;
                    test.Start();
                    Console.WriteLine(Bridge.Probe(test.BoundPort).GetAwaiter().GetResult());
                    return 0;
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
