using System.Text.Json;

namespace S9A1.LauncherUI;

internal static class LauncherClientContext
{
    internal static string ServerRoot(string root) =>
        File.Exists(Path.Combine(root, "Tool", "Local-Run.ps1")) ? Path.Combine(root, "Server") : root;

    internal static string Resolve(string root, string? explicitClient, string savedClient)
    {
        if (!string.IsNullOrWhiteSpace(explicitClient)) return explicitClient;
        string configured = "";
        foreach (var name in new[] { "server.json", "local.json" })
        {
            var file = Path.Combine(ServerRoot(root), "config", name);
            if (!File.Exists(file)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.TryGetProperty("Gameplay", out var gameplay) &&
                gameplay.TryGetProperty("ClientDirectory", out var path))
                configured = path.GetString() ?? "";
        }
        var environment = Environment.GetEnvironmentVariable("SERVE100_NEXT_Gameplay__ClientDirectory");
        if (!string.IsNullOrWhiteSpace(environment)) configured = environment;
        return string.IsNullOrWhiteSpace(configured) ? savedClient : configured;
    }
}
