using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using GmTool.Core.Services;

namespace GmTool.Host
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main()
        {
            try { SetProcessDPIAware(); } catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += (s, e) =>
            {
                LogService.Append("UI未处理异常: " + e.Exception.Message, "error", "UI");
                MessageBox.Show("发生异常:\n" + e.Exception.Message, "老唐GMTool 错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };

            string nodeDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "node.dll");
            if (!File.Exists(nodeDll))
            {
                MessageBox.Show("缺少 miniblink 核心库 node.dll，请确认 node.dll 位于程序同级目录。", "启动失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            Application.Run(new MainForm());
        }
    }
}
