using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace Citris60.Server;

public enum WireMode : byte
{
    Encrypted = 0,
    Plaintext = 1,
}

public sealed class ServerConfig
{
    public string PvfPath { get; set; } = "Script.pvf";
    public string Host { get; set; } = "127.0.0.1";
    public string AdvertisedHost { get; set; } = "127.0.0.1";
    public ushort Port { get; set; } = 7001;
    public ushort Hf2009Port { get; set; } = 17001;
    public ushort CitrisPort { get; set; } = 17002;
    public ushort CitrisBootstrapPort { get; set; } = 10005;
    public ushort GmControlPort { get; set; } = 27002;
    /// <summary>玩家版登录器注册口（server.ini [network] register_port，默认 7003；0 = 关闭）。明文 TCP 一行 JSON，新账号普通玩家 gm_enabled=0、cera=0。</summary>
    public ushort RegisterPort { get; set; } = 7003;
    /// <summary>对照原版 A12：假人用的 127.0.0.1 调试控制口（A12 为 7002），0 = 关闭。</summary>
    public ushort DebugControlPort { get; set; }
    /// <summary>
    /// 对照原版 A12：假人共用口令（town_console --password，默认 A12Single!）。
    /// 设置后，假人前缀的已有账号用这个口令也能登录（原版实录：robot_pk_* 库里存 pk_bot_internal，
    /// 但用 A12Single! 登录成功）。空 = 关闭，真人账号不受影响。
    /// </summary>
    public string A12BotPassword { get; set; } = string.Empty;
    public ushort NatPrimaryPort { get; set; } = 606;
    public ushort NatSecondaryPort { get; set; } = 562;
    public ushort RelayTcpPort { get; set; } = 5555;
    public ushort RelayUdpPort { get; set; } = 5555;
    public uint RelayMaxClients { get; set; } = 100;
    public string RelayHost { get; set; } = string.Empty;
    public string ChannelName { get; set; } = "Citris";
    public string ChannelScriptPath { get; set; } = "channel_info.etc";
    public string CitrisChannelScriptPath { get; set; } = "channel_info_60act8.etc";
    public string DatabasePath { get; set; } = "dnf_60act8.sqlite";
    public string SkillPointTablePath { get; set; } = "sp_table.etc";
    public string DailyItemRulesPath { get; set; } = "daily_items.etc";
    public string ScheduleOverridesPath { get; set; } = "open_schedules.etc";
    public string ClientDir { get; set; } = string.Empty;
    public bool SeedDefaultAccount { get; set; } = true;
    /// <summary>
    /// true = 登录时账号不存在则自动注册（开发便利，保留旧行为）；false = 未注册账号登录直接失败（对外发布版关闭）。
    /// server.ini: [database] auto_register_on_login=0
    /// </summary>
    public bool AutoRegisterOnLogin { get; set; } = true;
    /// <summary>
    /// true = 优先读运行目录的 channel_info.etc，PVF 里的只作后备（SuperDOF ACT12 就是这样用的）；
    /// false（默认）= 优先读 PVF 的 etc/channel_info.etc。server.ini: [network] channel_source=disk|pvf
    /// </summary>
    public bool PreferDiskChannelScript { get; set; }
    /// <summary>
    /// true = 中途离开副本不扣体力（不进入虚弱）。与 SuperDOF ACT12 相同：运行目录有 no_weakness.flag 且内容不是 0 时开启。
    /// </summary>
    public bool NoWeakness { get; set; }
    /// <summary>杀怪送点券规则（SuperDOF ACT12 的 kill_cera.ini）；运行目录没有这个文件时不启用。</summary>
    public KillCeraRules KillCera { get; set; } = new();
    public bool ClientGmMode { get; set; } = false;
    /// <summary>true = 允许在普通(非 PVP)频道处理决斗场命令。ACT8 客户端频道选择界面只列 type 0/3 频道，type 4+ 的 PVP 频道不可见；server.ini: [gameplay] pvp_any_channel=1 开启。</summary>
    public bool PvpAnyChannel { get; set; } = false;
    public WireMode Mode { get; set; } = WireMode.Encrypted;

    public ServerConfig Clone() => (ServerConfig)MemberwiseClone();
}

public static class RuntimeConfig
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileStringW(
        string lpAppName, string lpKeyName, string lpDefault,
        StringBuilder lpReturnedString, uint nSize, string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileIntW(
        string lpAppName, string lpKeyName, int nDefault, string lpFileName);

    public static string ServerExecutableDirectory()
    {
        string? processDir = Path.GetDirectoryName(Environment.ProcessPath);
        string baseDir = !string.IsNullOrEmpty(processDir) ? processDir : AppContext.BaseDirectory;
        return baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static void ResolveServerPaths(ServerConfig config, string? baseDir = null)
    {
        string root = Path.GetFullPath(baseDir ?? ServerExecutableDirectory());
        bool defaultPvfName = !Path.IsPathRooted(config.PvfPath) &&
                              string.Equals(config.PvfPath, "Script.pvf", StringComparison.OrdinalIgnoreCase);
        config.PvfPath = ResolveOne(root, config.PvfPath);
        if (defaultPvfName && !File.Exists(config.PvfPath))
        {
            string? clientPvf = TryLocateFallbackClientPvf(root);
            if (!string.IsNullOrEmpty(clientPvf))
                config.PvfPath = clientPvf;
        }
        config.ChannelScriptPath = ResolveOne(root, config.ChannelScriptPath);
        config.CitrisChannelScriptPath = ResolveOne(root, config.CitrisChannelScriptPath);
        config.DatabasePath = ResolveOne(root, config.DatabasePath);
        config.SkillPointTablePath = ResolveOne(root, config.SkillPointTablePath);
        config.DailyItemRulesPath = ResolveOne(root, config.DailyItemRulesPath);
        config.ScheduleOverridesPath = ResolveOne(root, config.ScheduleOverridesPath);

        if (!string.IsNullOrWhiteSpace(config.ClientDir))
        {
            string resolvedClient = ResolveOne(root, config.ClientDir.Trim());
            config.ClientDir = Directory.Exists(resolvedClient) ? resolvedClient : string.Empty;
        }
        else
        {
            config.ClientDir = TryLocateDefaultClientDir(root, config.PvfPath);
        }
    }

    public static string TryLocateClientDirFromPvf(string? pvfPath)
    {
        if (string.IsNullOrWhiteSpace(pvfPath))
            return string.Empty;
        try
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(pvfPath.Trim()));
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && File.Exists(Path.Combine(dir, "DNF.exe")))
                return dir;
        }
        catch
        {
            // 忽略非法路径或无权限目录
        }
        return string.Empty;
    }

    private static string TryLocateDefaultClientDir(string runtimeDir, string? pvfPath = null)
    {
        static bool TryAccept(string? dir, out string full)
        {
            full = string.Empty;
            if (string.IsNullOrWhiteSpace(dir))
                return false;
            try
            {
                string candidate = Path.GetFullPath(dir.Trim());
                if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "DNF.exe")))
                {
                    full = candidate;
                    return true;
                }
            }
            catch
            {
                // 忽略非法路径或无权限目录
            }
            return false;
        }

        if (TryAccept(Environment.GetEnvironmentVariable("CITRIS_CLIENT_DIR"), out string envDir))
            return envDir;

        string fromPvf = TryLocateClientDirFromPvf(pvfPath);
        if (!string.IsNullOrEmpty(fromPvf))
            return fromPvf;

        string? parent1 = Path.GetDirectoryName(runtimeDir);
        if (!string.IsNullOrEmpty(parent1))
        {
            if (TryAccept(Path.Combine(parent1, "client"), out string c1))
                return c1;

            string? parent2 = Path.GetDirectoryName(parent1);
            if (!string.IsNullOrEmpty(parent2) && TryAccept(Path.Combine(parent2, "client"), out string c2))
                return c2;
        }

        return string.Empty;
    }

    private static string? TryLocateFallbackClientPvf(string runtimeDir)
    {
        var candidates = new List<string>();
        string? envClient = Environment.GetEnvironmentVariable("CITRIS_CLIENT_DIR");
        if (!string.IsNullOrWhiteSpace(envClient))
            candidates.Add(Path.Combine(envClient, "Script.pvf"));

        string exeDir = ServerExecutableDirectory();
        candidates.Add(Path.Combine(exeDir, "Script.pvf"));
        candidates.Add(Path.Combine(exeDir, "citris-60", "Script.pvf"));
        candidates.Add(Path.Combine(exeDir, "client", "Script.pvf"));

        string? parent = Path.GetDirectoryName(runtimeDir);
        for (int depth = 0; depth < 2 && !string.IsNullOrEmpty(parent); depth++)
        {
            candidates.Add(Path.Combine(parent, "Script.pvf"));
            candidates.Add(Path.Combine(parent, "citris-60", "Script.pvf"));
            candidates.Add(Path.Combine(parent, "client", "Script.pvf"));
            try
            {
                foreach (string sub in Directory.GetDirectories(parent))
                {
                    if (File.Exists(Path.Combine(sub, "DNF.exe")))
                        candidates.Add(Path.Combine(sub, "Script.pvf"));
                }
            }
            catch
            {
                // 忽略只读或无权限子目录扫描异常
            }
            parent = Path.GetDirectoryName(parent);
        }

        foreach (string candidate in candidates)
        {
            if (PvfConverter.TryInspectFile(candidate, out _, out _, out _))
                return Path.GetFullPath(candidate);
        }

        return null;
    }

    public static void LoadServerSettings(ServerConfig config, string directory)
    {
        string fullDir = Path.GetFullPath(directory);
        string iniFile = Path.Combine(fullDir, "server.ini");

        string ReadAddress(string key, string current)
        {
            var sb = new StringBuilder(256);
            GetPrivateProfileStringW("network", key, current, sb, (uint)sb.Capacity, iniFile);
            string text = EnsureAscii(sb.ToString());
            if (!IPAddress.TryParse(text, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                throw new InvalidOperationException($"server.ini requires IPv4 addresses ({key}={text})");
            return text;
        }

        ushort ReadRequiredPort(string key, ushort current)
        {
            uint n = GetPrivateProfileIntW("network", key, current, iniFile);
            if (n == 0 || n > 65535)
                throw new InvalidOperationException($"server.ini port must be 1..65535 ({key}={n})");
            return (ushort)n;
        }

        ushort ReadOptionalPort(string key, ushort current)
        {
            uint n = GetPrivateProfileIntW("network", key, current, iniFile);
            if (n > 65535)
                throw new InvalidOperationException($"server.ini optional port must be 0..65535 ({key}={n})");
            return (ushort)n;
        }

        config.Host = ReadAddress("listen_ip", config.Host);
        config.AdvertisedHost = ReadAddress("client_ip", config.AdvertisedHost);
        config.Port = ReadRequiredPort("port", config.Port);
        config.NatPrimaryPort = ReadRequiredPort("nat_primary_port", config.NatPrimaryPort);
        config.NatSecondaryPort = ReadRequiredPort("nat_secondary_port", config.NatSecondaryPort);
        config.RelayTcpPort = ReadRequiredPort("relay_tcp_port", config.RelayTcpPort);
        config.RelayUdpPort = ReadRequiredPort("relay_udp_port", config.RelayUdpPort);
        config.Hf2009Port = ReadOptionalPort("hf2009_port", config.Hf2009Port);
        config.CitrisPort = ReadOptionalPort("citris_port", config.CitrisPort);
        config.CitrisBootstrapPort = ReadOptionalPort("bootstrap_port", config.CitrisBootstrapPort);
        config.GmControlPort = ReadOptionalPort("gm_control_port", config.GmControlPort);
        config.RegisterPort = ReadOptionalPort("register_port", config.RegisterPort);
        config.DebugControlPort = ReadOptionalPort("debug_control_port", config.DebugControlPort);

        var botPasswordBuf = new StringBuilder(64);
        GetPrivateProfileStringW("network", "a12_bot_password", "", botPasswordBuf, (uint)botPasswordBuf.Capacity, iniFile);
        config.A12BotPassword = botPasswordBuf.ToString().Trim();

        var channelNameBuf = new StringBuilder(64);
        GetPrivateProfileStringW("network", "channel_name", config.ChannelName, channelNameBuf, (uint)channelNameBuf.Capacity, iniFile);
        if (channelNameBuf.ToString().Trim().Length > 0)
            config.ChannelName = channelNameBuf.ToString().Trim();

        var channelSource = new StringBuilder(16);
        GetPrivateProfileStringW("network", "channel_source", "pvf", channelSource, (uint)channelSource.Capacity, iniFile);
        config.PreferDiskChannelScript = string.Equals(channelSource.ToString().Trim(), "disk", StringComparison.OrdinalIgnoreCase);

        var pvfName = new StringBuilder(520);
        GetPrivateProfileStringW("pvf", "file", config.PvfPath, pvfName, (uint)pvfName.Capacity, iniFile);
        if (pvfName.Length > 0)
            config.PvfPath = pvfName.ToString();

        var dbName = new StringBuilder(520);
        GetPrivateProfileStringW("database", "file", config.DatabasePath, dbName, (uint)dbName.Capacity, iniFile);
        if (dbName.Length > 0)
            config.DatabasePath = dbName.ToString();

        config.SeedDefaultAccount = GetPrivateProfileIntW("database", "seed_default_account",
            config.SeedDefaultAccount ? 1 : 0, iniFile) != 0;
        config.AutoRegisterOnLogin = GetPrivateProfileIntW("database", "auto_register_on_login",
            config.AutoRegisterOnLogin ? 1 : 0, iniFile) != 0;
        config.ClientGmMode = GetPrivateProfileIntW("gameplay", "client_gm_mode",
            config.ClientGmMode ? 1 : 0, iniFile) != 0;
        config.PvpAnyChannel = GetPrivateProfileIntW("gameplay", "pvp_any_channel",
            config.PvpAnyChannel ? 1 : 0, iniFile) != 0;

        var clientDirBuf = new StringBuilder(520);
        GetPrivateProfileStringW("client", "dir", string.Empty, clientDirBuf, (uint)clientDirBuf.Capacity, iniFile);
        string configuredClientDir = clientDirBuf.ToString().Trim();
        if (configuredClientDir.Length > 0)
            config.ClientDir = configuredClientDir;

        string killCeraIni = Path.Combine(fullDir, "kill_cera.ini");
        if (File.Exists(killCeraIni))
        {
            uint K(string key, uint def) => GetPrivateProfileIntW("kill_cera", key, (int)def, killCeraIni);
            config.KillCera = new KillCeraRules
            {
                Enabled = K("enabled", 0) != 0,
                DailyLimit = K("daily_limit", 50000),
                Normal = K("normal", 10),
                Elite = K("elite", 30),
                Boss = K("boss", 300),
                ChancePercent = Math.Min(100u, K("chance_percent", 60)),
            };
        }

        string noWeaknessFlag = Path.Combine(fullDir, "no_weakness.flag");
        config.NoWeakness = File.Exists(noWeaknessFlag) && File.ReadAllText(noWeaknessFlag).Trim() != "0";

        ResolveServerPaths(config, fullDir);
    }

    public static void LoadRelaySettings(ServerConfig config)
    {
        string? dir = Path.GetDirectoryName(config.DatabasePath);
        if (string.IsNullOrEmpty(dir)) return;
        string relayIni = Path.Combine(dir, "relay.ini");
        if (!File.Exists(relayIni)) return;

        uint tcp = GetPrivateProfileIntW("server", "this_tcp_port", config.RelayTcpPort, relayIni);
        uint udp = GetPrivateProfileIntW("server", "this_udp_port", config.RelayUdpPort, relayIni);
        uint count = GetPrivateProfileIntW("server", "max_client", (int)config.RelayMaxClients, relayIni);
        if (tcp > ushort.MaxValue || udp > ushort.MaxValue || count == 0)
            throw new InvalidOperationException("Invalid relay.ini port or max_client");

        config.RelayTcpPort = (ushort)tcp;
        config.RelayUdpPort = (ushort)udp;
        config.RelayMaxClients = count;

        var host = new StringBuilder(256);
        GetPrivateProfileStringW("server", "this_ip", string.Empty, host, (uint)host.Capacity, relayIni);
        config.RelayHost = EnsureAscii(host.ToString());
    }

    private static string ResolveOne(string baseDir, string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDir, path));
    }

    private static string EnsureAscii(string text)
    {
        foreach (char c in text)
        {
            if (c > 127)
                throw new InvalidOperationException("Network setting must contain ASCII characters");
        }
        return text;
    }
}

/// <summary>
/// SuperDOF ACT12 的"杀怪送点券"规则（kill_cera.ini [kill_cera]）。
/// 已实现：普通/精英/Boss 按概率送点券、每日上限。
/// 未实现：level_up_base / level_up_per_level（升级奖励）、milestone_percent、otherverse_clear（异界通关奖励）。
/// </summary>
public sealed class KillCeraRules
{
    public bool Enabled { get; set; }
    public uint DailyLimit { get; set; } = 50000;
    public uint Normal { get; set; } = 10;
    public uint Elite { get; set; } = 30;
    public uint Boss { get; set; } = 300;
    public uint ChancePercent { get; set; } = 60;

    /// <summary>按怪物角色取点券数：role 3 = Boss，1/2 = 精英，其余普通。</summary>
    public uint AmountFor(byte role) => role switch
    {
        3 => Boss,
        1 or 2 => Elite,
        _ => Normal,
    };
}
