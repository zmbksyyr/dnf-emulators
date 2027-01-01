using System.Text.Json;

namespace MokeGM;

internal sealed record ConsoleEndpoint(Uri Home, bool ShowUrlBar)
{
    public const string DefaultUrl = "http://127.0.0.1:18082/console/";

    public static ConsoleEndpoint Resolve(string[] args, Func<string?> readConfig)
    {
        string? value = null;
        bool show = false;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.ToLowerInvariant() is "--show-url" or "-show-url" or "/show-url")
            {
                show = true;
                continue;
            }
            if (value is not null) throw new FormatException();
            if (arg.Equals("--console-url", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                value = args[++i];
            else if (arg.StartsWith("--console-url=", StringComparison.OrdinalIgnoreCase))
                value = arg["--console-url=".Length..];
            else throw new FormatException();
        }

        if (value is null && readConfig() is string json)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("consoleUrl", out var field) || field.ValueKind != JsonValueKind.String)
                throw new FormatException();
            value = field.GetString();
        }

        if (!TryLocalUrl(value ?? DefaultUrl, out var home) || home.Query != "" || home.Fragment != "" ||
            home.AbsolutePath is not ("/console" or "/console/")) throw new FormatException();
        return new ConsoleEndpoint(new Uri(home, "/console/"), show);
    }

    public bool Allows(string? address) => TryLocalUrl(address, out var target) &&
        Home.Scheme == target.Scheme && Home.Host == target.Host && Home.Port == target.Port;

    private static bool TryLocalUrl(string? address, out Uri parsed)
    {
        parsed = null!;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || !url.IsWellFormedOriginalString() ||
            url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 || url.Port < 1 ||
            url.Host is not ("127.0.0.1" or "localhost" or "[::1]")) return false;
        parsed = url;
        return true;
    }
}
