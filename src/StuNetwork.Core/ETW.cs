using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace StuNetwork.Core
{
    internal class ETW
    {
        static void Main(string[] args)
        {
            //多线程
            Task.Run(() => StartEtwSession());

            Console.WriteLine("正在监听网络事件... 按任意键退出。");
            Console.ReadKey();
        }

        private static void StartEtwSession()
        {
            using var session = new TraceEventSession("MyKernelNetworkSession");
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

            session.Source.Kernel.UdpIpRecv += data =>
            {
                Console.WriteLine("dpr");

                Console.WriteLine(data.ToString());
            };

            session.Source.Kernel.UdpIpSend += data =>
            {
                Console.WriteLine("dps");

                Console.WriteLine(data.ToString());
            };
            session.Source.Process();
        }
    }
}