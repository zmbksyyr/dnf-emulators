using System.Diagnostics;

internal static class ServerLaunchEnvironment
{
    private static readonly KeyValuePair<string, string>[] Values =
    [
        new("DFO_CONSUMABLE_CAPSULE", "1"),
        new("DFO_DIAGNOSTICS_EVENTS", "1"),
        new("DFO_PASS_PUSH", "1"),
        new("DFO_TITLE_APPLY", "1"),
        new("DFO_TITLE_RAW", "1"),
        // Explicitly bind the verified source1000/q6575 rollout; do not inherit a parent profile.
        new("DFO_TITLE_USE_PROFILE", "recovery-food-use-v1"),
        new("DFO_AUCTION_ARMED", "0"),
        new("DFO_TITLE_WIRE_110", "1"),
        new("DFO_TITLE_WIRE_110_SLOT", "client"),
        new("DFO_TITLE_WIRE_110_EQUIP_SOURCE", "0")
    ];

    public static void Configure(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        string serverDirectory = Path.GetDirectoryName(Path.GetFullPath(startInfo.FileName))
            ?? throw new ArgumentException("Server executable has no containing directory", nameof(startInfo));
        string mainDatabase = Path.Combine(serverDirectory, "data", "dnf115cn.db");
        foreach (string key in new[] { "DOTNET_STARTUP_HOOKS", "DNF5617_ACCOUNT", "DNF5617_PASSWORD" })
            startInfo.Environment.Remove(key);
        foreach (var (key, value) in Values)
            startInfo.Environment[key] = value;
        startInfo.Environment["DFO_MAIN_DB"] = mainDatabase;
        startInfo.Environment["DFO_DB_PATH"] = mainDatabase;
        startInfo.Environment["DNF_AUCTION_MAIN_DB"] = mainDatabase;
        startInfo.Environment["DFO_GUILD_DB"] = Path.Combine(serverDirectory, "data", "guild.db");
    }
}

