using System.Text.Json;
internal static class LauncherProbe
{
    public static readonly string[] Routes =
    [
        "/api/status", "/gm/social/catalog",
        "/gm/capabilities", "/gm/activities", "/gm/drop-rates", "/gm/drop-catalog", "/gm/drop-regions",
        "/gm/dungeon-difficulty/rules/state", "/gm/dungeon-difficulty/rules/catalog", "/gm/dungeon-difficulty/rules/details", "/gm/dungeon-difficulty/rules/policies", "/gm/tool/health", "/gm/tool/weiyang/catalog"
    ];
    public static string? OutputPath(string[] args)
    {
        int index = Array.IndexOf(args, "--result");
        return index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : null;
    }
    public static async Task<int> Run(string[] args)
    {
        var results = new List<object>();
        bool ok = true;
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        var endpoint = LauncherOperations.Endpoint(LauncherOperations.PackageRoot);
        foreach (string path in Routes)
        {
            try
            {
                using var response = await http.GetAsync(new Uri(endpoint, path));
                int status = (int)response.StatusCode;
                bool pass = status == 200;
                ok &= pass;
                results.Add(new
                {
                    path,
                    status,
                    pass,
                    bytes = (await response.Content.ReadAsByteArrayAsync()).Length
                });
            }
            catch (Exception ex) { ok = false; results.Add(new { path, pass = false, error = ex.GetType().Name }); }
        }
        var report = new
        {
            status = ok ? "PASS" : "FAIL",
            readOnly = true,
            endpoint = endpoint.ToString(),
            routes = results,
            ports = await LauncherOperations.PortSummary(LauncherOperations.PackageRoot, CancellationToken.None),
            elevationRequired = true,
            sourceBaseline = "56.2.17.0"
        };
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        var output = OutputPath(args);
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, json);
        }
        Console.WriteLine(json);
        return ok ? 0 : 1;
    }
}
