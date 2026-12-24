// Offline regression: compiling/running this entry never starts a server or UI.
using System;
using System.Net;
using DfoServerLauncher115;

internal static class ServerLauncherNetworkCheck
{
    private static string Value(string args, string flag)
    {
        var words = args.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < words.Length; i++)
            if (words[i] == flag) return words[i + 1];
        throw new Exception("Missing argument: " + flag);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static int Main()
    {
        // A leftover public IP, or the old local IP passed by a caller, must not
        // leak into the local directory. Native evidence: .1 fails, .2 passes.
        foreach (var input in new[] { null, "127.0.0.1", "192.0.2.124" })
        {
            var args = LauncherForm.GameNetworkArguments(false, input);
            var host = Value(args, "-advertise-host");
            Require(IPAddress.IsLoopback(IPAddress.Parse(host)), "Local game must stay on loopback");
            Require(host != "127.0.0.1", "Native auto-selection excludes this host");
            Require(host == "127.0.0.2", "Must match native IP-filter success vector");
            Require(Value(args, "-game-listen") == host + ":7101", "Advertised endpoint must be bound");
        }
        foreach (var host in new[] { "192.0.2.124", "192.168.31.20" })
        {
            var args = LauncherForm.GameNetworkArguments(true, host);
            Require(Value(args, "-game-listen") == "0.0.0.0:7101", "Public listener must accept remote clients");
            Require(Value(args, "-advertise-host") == host, "Public host must be preserved");
        }
        Console.WriteLine("PASS: local native IP filter, local bind/advertise consistency, public/LAN addressing (5 cases)");
        return 0;
    }
}
