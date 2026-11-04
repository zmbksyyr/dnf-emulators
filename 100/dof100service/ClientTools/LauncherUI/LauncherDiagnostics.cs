using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace S9A1.LauncherUI;

internal static class LauncherDiagnostics
{
    internal static string DirectoryFor(string root) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "S9A1", "LauncherUI", "logs",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToLowerInvariant())))[..24]);

    internal static string CreateLog(string root, string operation)
    {
        var directory = DirectoryFor(root); Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, $"{operation}\n项目：{root}\n服务端日志目录：{Path.Combine(LauncherClientContext.ServerRoot(root), "runtime")}\n", new UTF8Encoding(true));
        return path;
    }

    internal static void Append(string path, string detail) => File.AppendAllText(path, detail + Environment.NewLine, Encoding.UTF8);

    // UAC shell execution cannot redirect streams. An elevated parent runs the
    // original PowerShell as a child and records both streams plus its exit code.
    // Literal single-quoted tokens preserve spaces, apostrophes and PS metacharacters.
    internal static ProcessStartInfo Capture(ProcessStartInfo original, string logPath)
    {
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        string arguments = string.Join(",", original.ArgumentList.Select(Literal));
        string command = "$ErrorActionPreference='Continue'; $global:LASTEXITCODE=1; try { & " + Literal(original.FileName)
            + " @(" + arguments + ") *>&1 | Out-File -LiteralPath " + Literal(logPath) + " -Append -Encoding UTF8"
            + "; $result=$LASTEXITCODE; Add-Content -LiteralPath " + Literal(logPath)
            + " -Encoding UTF8 -Value ('启动脚本退出码：'+$result); exit $result } catch { ($_ | Out-String) | Add-Content -LiteralPath "
            + Literal(logPath) + " -Encoding UTF8; exit 1 }";
        var start = new ProcessStartInfo(original.FileName) { WorkingDirectory = original.WorkingDirectory,
            UseShellExecute = original.UseShellExecute, Verb = original.Verb, WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true };
        foreach (string argument in new[] {"-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(command))}) start.ArgumentList.Add(argument);
        return start;
    }
}
