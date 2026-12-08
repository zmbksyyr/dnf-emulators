namespace GmTool.Core.Utils
{
    /// <summary>
    /// 工具版本号：发布日期 + 当天第几版，例如 20261208_1、20261208_2。
    /// 不要手改，发布（拷到 dist）前运行 devtools\bump_version.ps1 自动递增。
    /// 显示在窗口标题、「关于」页、启动日志里。
    /// </summary>
    public static class AppVersion
    {
        public const string Value = "20261208_1";
    }
}
