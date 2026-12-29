using System.Text;
using System.Windows.Forms;

namespace Citris60.Server;

public static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return ServerBootstrap.Run(args);
    }
}

internal static partial class ServerBootstrap
{
    public static int Run(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--webgm", StringComparison.OrdinalIgnoreCase))
            return WebGmHost.Run(args[1..]);

        if (args.Length > 0 && string.Equals(args[0], "--convert-pvf", StringComparison.OrdinalIgnoreCase))
            return RunPvfConvertCli(args[1..]);

        // 2026-12-22 s162 调试：打印稀有装扮兑换券自选目录（--rare-catalog <Script.pvf> [job]）
        if (args.Length > 0 && string.Equals(args[0], "--rare-catalog", StringComparison.OrdinalIgnoreCase))
            return RunRareCatalogCli(args[1..]);

        var config = new ServerConfig();
        bool check = false;
        bool serve = false;
        bool explicitDataDir = false;
        string? explicitPvfPath = null;
        string directory = RuntimeConfig.ServerExecutableDirectory();

        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--check", StringComparison.OrdinalIgnoreCase))
                check = true;
            else if (string.Equals(args[i], "--serve", StringComparison.OrdinalIgnoreCase))
                serve = true;
            else if (string.Equals(args[i], "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                directory = Path.GetFullPath(args[++i]);
                explicitDataDir = true;
            }
            else if (string.Equals(args[i], "--pvf", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                explicitPvfPath = Path.GetFullPath(args[++i]);
            }
        }

        if (!explicitDataDir)
            directory = ResolveDefaultRuntimeDirectory();

        EnsureDefaultConfigFiles(directory);
        LogSink.Instance.ConfigureFile(Path.Combine(directory, "server_log.txt"));

        try
        {
            RuntimeConfig.LoadServerSettings(config, directory);
            if (!string.IsNullOrEmpty(explicitPvfPath))
            {
                config.PvfPath = explicitPvfPath;
                if (string.IsNullOrEmpty(config.ClientDir))
                    config.ClientDir = RuntimeConfig.TryLocateClientDirFromPvf(explicitPvfPath);
            }
        }
        catch (Exception ex)
        {
            DnfLog.Err("config", $"Invalid server configuration: {ex.Message}");
            if (!check && !serve)
            {
                MessageBox.Show(ex.Message, "60ACT8 Server - 配置错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 1;
        }

        if (check)
        {
            config.Port = 0;
            config.Hf2009Port = 0;
            config.CitrisPort = 0;
            config.CitrisBootstrapPort = 0;
            config.GmControlPort = 0;
            config.RegisterPort = 0;
            config.NatPrimaryPort = 0;
            config.NatSecondaryPort = 0;
            config.RelayTcpPort = 0;
            config.RelayUdpPort = 0;

            using var server = ServerCore.StartServerFromConfig(config);
            int code = server.Running ? 0 : 1;
            server.Stop();
            return code;
        }

        if (serve)
        {
            using var server = ServerCore.StartServerFromConfig(config);
            if (!server.Running)
                return 1;

            DnfLog.Info("server", $"[READY] 60ACT8 server ready (core={config.Port}, hf2009={config.Hf2009Port}, citris={config.CitrisPort}, gm={config.GmControlPort})");

            string stopFile = Path.Combine(directory, "stop.request");
            using var cancelEvent = new ManualResetEventSlim(false);
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true;
                cancelEvent.Set();
            };
            Console.CancelKeyPress += onCancel;
            try
            {
                while (server.Running && !cancelEvent.IsSet && !File.Exists(stopFile))
                    Thread.Sleep(200);
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
                server.Stop();
                if (File.Exists(stopFile))
                {
                    try { File.Delete(stopFile); } catch { }
                }
            }
            return 0;
        }

        using var singleton = new Mutex(true, @"Local\DNF_60ACT8_Standalone_Server", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("60ACT8 服务端已在运行中。", "60ACT8 Server",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 2;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var form = new ServerDashboardForm(config, directory);
        Application.Run(form);
        return 0;
    }

    /// <summary>2026-12-22 s162：命令行打印稀有装扮兑换券自选目录（排查装备名/属性解析用）。</summary>
    private static int RunRareCatalogCli(string[] args)
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
        if (args.Length < 1)
        {
            Console.WriteLine("用法: 60ACT8.Server.exe --rare-catalog <Script.pvf> [job]");
            return 2;
        }
        int job = args.Length > 1 && int.TryParse(args[1], out int j) ? j : 0;
        var pvf = new PvfReader(Path.GetFullPath(args[0]));
        QolRareVoucherRules.Catalog? cat = QolRareVoucherRules.Get(pvf, job);
        if (cat is null) { Console.WriteLine("no catalog"); return 1; }
        Console.WriteLine($"job={job} sets={cat.SetNames.Count} entries={cat.Entries.Count}");
        Console.WriteLine("sets=" + string.Join(" ~ ", cat.SetNames));
        foreach (QolRareVoucherRules.Entry e in cat.Entries)
            Console.WriteLine($"#{e.Index} set{e.SetIndex} part{e.PartIndex} id={e.ItemId} name={e.Name} opts=[{(e.Options.Count > 0 ? string.Join(" | ", e.Options) : "(none)")}]");
        return 0;
    }

    private static int RunPvfConvertCli(string[] args)
    {
        string? inputPath = null;
        string? outputPath = null;
        string formatArg = "auto";
        string? keyHex = null;
        bool inPlace = false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (string.Equals(a, "--format", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                formatArg = args[++i];
            else if (string.Equals(a, "--key-hex", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                keyHex = args[++i];
            else if (string.Equals(a, "--in-place", StringComparison.OrdinalIgnoreCase))
                inPlace = true;
            else if (!a.StartsWith('-'))
            {
                if (inputPath is null)
                    inputPath = a;
                else if (outputPath is null)
                    outputPath = a;
                else if (formatArg == "auto")
                    formatArg = a;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath))
        {
            Console.Error.WriteLine("用法: 60ACT8.Server.exe --convert-pvf <输入.pvf> [输出.pvf] [--format auto|standard|citris] [--in-place] [--key-hex <32位十六进制密钥>]");
            return 2;
        }

        PvfKeyMaterial keyMaterial;
        try
        {
            keyMaterial = string.IsNullOrWhiteSpace(keyHex)
                ? PvfKeyMaterial.CitrisDefault
                : PvfKeyMaterial.FromKeyHex(keyHex);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[PVF转换失败] 密钥参数错误: {ex.Message}");
            return 2;
        }

        PvfConvertTarget target = formatArg.Trim().ToLowerInvariant() switch
        {
            "standard" or "std" or "guid" => PvfConvertTarget.StandardGuid,
            "citris" or "client" or "enc" or "encrypted" => PvfConvertTarget.CitrisEncrypted,
            "auto" or "" => PvfConvertTarget.Auto,
            _ => (PvfConvertTarget)255,
        };
        if ((byte)target == 255)
        {
            Console.Error.WriteLine($"[PVF转换失败] 未知的目标格式 '{formatArg}'，可选值为 auto、standard 或 citris。");
            return 2;
        }

        string fullInput = Path.GetFullPath(inputPath);
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            if (inPlace)
            {
                outputPath = fullInput;
            }
            else
            {
                PvfConverter.TryInspectFile(fullInput, out var detected, out _, out _, keyMaterial);
                string suffix = (target == PvfConvertTarget.StandardGuid ||
                                 (target == PvfConvertTarget.Auto && detected == PvfContainerFormat.CitrisEncrypted))
                    ? ".standard.pvf"
                    : ".citris.pvf";
                string dir = Path.GetDirectoryName(fullInput) ?? ".";
                string stem = Path.GetFileNameWithoutExtension(fullInput);
                outputPath = Path.Combine(dir, stem + suffix);
            }
        }

        bool ok = PvfConverter.ConvertFile(fullInput, outputPath, target, out string msg, keyMaterial);
        if (ok)
        {
            Console.WriteLine($"[PVF转换] {msg}");
            return 0;
        }

        Console.Error.WriteLine($"[PVF转换失败] {msg}");
        return 1;
    }

    internal static string ResolveDefaultRuntimeDirectory()
    {
        string exeDir = RuntimeConfig.ServerExecutableDirectory();
        if (File.Exists(Path.Combine(exeDir, "Script.pvf")) || File.Exists(Path.Combine(exeDir, "server.ini")))
            return exeDir;

        // 从 bin\Release\net10.0-windows 向上遍历定位仓库根目录下的 runtime\ 与 config\
        string? current = exeDir;
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(current); depth++)
        {
            string runtimeDir = Path.Combine(current, "runtime");
            string configDir = Path.Combine(current, "config");
            if (File.Exists(Path.Combine(runtimeDir, "Script.pvf")) ||
                File.Exists(Path.Combine(runtimeDir, "server.ini")) ||
                Directory.Exists(configDir))
            {
                try
                {
                    Directory.CreateDirectory(runtimeDir);
                    if (Directory.Exists(configDir))
                    {
                        foreach (string file in Directory.GetFiles(configDir))
                        {
                            string dst = Path.Combine(runtimeDir, Path.GetFileName(file));
                            if (!File.Exists(dst))
                                File.Copy(file, dst);
                        }
                        string scriptSrc = Path.Combine(configDir, "script");
                        string scriptDst = Path.Combine(runtimeDir, "script");
                        if (Directory.Exists(scriptSrc))
                        {
                            Directory.CreateDirectory(scriptDst);
                            foreach (string sfile in Directory.GetFiles(scriptSrc))
                            {
                                string dst = Path.Combine(scriptDst, Path.GetFileName(sfile));
                                if (!File.Exists(dst))
                                    File.Copy(sfile, dst);
                            }
                        }
                    }
                }
                catch
                {
                    // 忽略非致命同步异常
                }
                return runtimeDir;
            }
            current = Path.GetDirectoryName(current);
        }

        return exeDir;
    }

    internal static void EnsureDefaultConfigFiles(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var asm = typeof(Program).Assembly;
            const string prefix = "DefaultConfig/";
            foreach (string resourceName in asm.GetManifestResourceNames())
            {
                if (!resourceName.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                string relativePath = resourceName[prefix.Length..].Replace('/', Path.DirectorySeparatorChar);
                string targetPath = Path.Combine(directory, relativePath);
                if (File.Exists(targetPath))
                    continue;

                string? parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                using Stream? stream = asm.GetManifestResourceStream(resourceName);
                if (stream is null)
                    continue;

                using var outFile = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                stream.CopyTo(outFile);
            }
        }
        catch
        {
            // 非致命异常交由后续配置读取精确报错
        }
    }
}
