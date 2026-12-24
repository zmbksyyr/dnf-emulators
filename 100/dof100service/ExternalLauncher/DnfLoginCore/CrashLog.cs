using System.Text;

namespace DnfLogin;

/// <summary>
/// 未处理异常落盘：追加到登录器目录的 dnflogin-error.log（超过 512 KB 轮转成 .old）。
/// 「导出诊断包」会把 dnflogin-error.log 的最近若干行一起带走，界面只显示一句中文提示。
/// 写日志失败也绝不再抛：诊断不能影响登录。
/// </summary>
internal static class CrashLog
{
    const int MaxBytes = 512 * 1024;
    public const string FileName = "dnflogin-error.log";

    public static string FilePath(string home) => Path.Combine(home, FileName);

    public static void Append(string home, string source, object? error)
    {
        try
        {
            string path = FilePath(home);
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    string old = path + ".old";
                    try { if (File.Exists(old)) File.Delete(old); } catch { }
                    try { File.Move(path, old); } catch { }
                }
            }
            catch { }

            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] v" + Program.Version + " " + source
                + Environment.NewLine + (error?.ToString() ?? "(无异常对象)") + Environment.NewLine + Environment.NewLine;
            File.AppendAllText(path, line, new UTF8Encoding(false));
        }
        catch { }
    }

    /// <summary>GUI 主流程启动时调用一次：两个未处理异常入口都记日志。</summary>
    public static void Install(string home)
    {
        try { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); } catch { }

        Application.ThreadException += (_, e) =>
        {
            Append(home, "界面线程未处理异常", e.Exception);
            // 原来这里是 WinForms 默认的英文异常对话框（继续 / 退出）。保留「可以继续」的语义，
            // 只是换成能看懂的中文，并告诉用户下一步可以导出诊断包。
            try
            {
                MessageBox.Show("程序遇到一个未处理的错误：\n" + e.Exception.Message +
                    "\n\n错误详情已写入 dnflogin-error.log。\n点「确定」后可以继续使用；如果反复出现，请点右上角「导出诊断包」，把压缩包发给开发者。",
                    "DNF100 登录器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Append(home, "进程未处理异常（IsTerminating=" + e.IsTerminating + "）", e.ExceptionObject);
    }
}
