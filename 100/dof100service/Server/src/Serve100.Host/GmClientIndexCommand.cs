using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

/// <summary>Builds a read-only client resource index for the launcher GM catalog.</summary>
internal static class GmClientIndexCommand
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private sealed record Catalog(string Version, DateTimeOffset GeneratedUtc, string ClientPath,
        PvfInfo Pvf, ImagePackInfo ImagePacks2, DatabaseInfo Database, GmCatalogItem[] Items, bool Ready);
    private sealed record PvfInfo(string Path, long Size, string Sha256, int EquipmentCount, int StackableCount, bool CacheHit, int UnnamedCount);
    private sealed record ImagePackInfo(int FileCount, long Bytes);
    private sealed record CharacterInfo(ushort Id, string Name);
    private sealed record DatabaseInfo(int FileCount, long Bytes, CharacterInfo[] Characters);

    public static async Task<int> RunAsync(string[] args)
    {
        string? client = null, output = null, serverRoot = null;
        for (int at = 0; at < args.Length; at++)
        {
            string name = args[at];
            if (name == "--gm-index") continue;
            if (name is not ("--client" or "--output" or "--server-root") || at + 1 >= args.Length)
                throw new ArgumentException("GM index arguments require --client and --output, with optional --server-root");
            string value = args[++at];
            if (name == "--client") client ??= value;
            else if (name == "--output") output ??= value;
            else serverRoot ??= value;
        }
        if (string.IsNullOrWhiteSpace(client) || string.IsNullOrWhiteSpace(output))
            throw new ArgumentException("Missing --client or --output");
        client = Path.GetFullPath(client);
        output = Path.GetFullPath(output);
        string pvf = Path.Combine(client, "Script.pvf");
        string imageRoot = Path.Combine(client, "ImagePacks2");
        if (!File.Exists(pvf)) throw new FileNotFoundException("Script.pvf was not found", pvf);
        if (!Directory.Exists(imageRoot)) throw new DirectoryNotFoundException("ImagePacks2 was not found: " + imageRoot);

        string? profile = new[]
        {
            Path.Combine(client, "Client100Profile.json"),
            !string.IsNullOrWhiteSpace(serverRoot) ? Path.Combine(Path.GetFullPath(serverRoot), "Server", "Data", "Pvf", "Client100Profile.json") : "",
            !string.IsNullOrWhiteSpace(serverRoot) ? Path.Combine(Path.GetFullPath(serverRoot), "Data", "Pvf", "Client100Profile.json") : ""
        }.FirstOrDefault(File.Exists);
        var indexed = await GmItemCatalog.LoadAsync(pvf, profile, Path.Combine(Path.GetDirectoryName(output)!, "item-index.json"));
        var items = indexed.Items;
        int equipment = items.Count(i => i.Kind == "equipment"), stackable = items.Count(i => i.Kind == "stackable");
        var imageFiles = Directory.EnumerateFiles(imageRoot, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".npk", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".im2", StringComparison.OrdinalIgnoreCase)).ToArray();
        string? databasePath = null;
        if (!string.IsNullOrWhiteSpace(serverRoot))
        {
            using var configuration = EffectiveConfiguration.Load(Path.GetFullPath(serverRoot));
            databasePath = Program.GameDatabase(configuration.OwnedRuntimePath("Storage:Database"), true);
        }
        var databaseFiles = databasePath is not null && File.Exists(databasePath) ? new[] { databasePath } : Array.Empty<string>();
        var characters = Array.Empty<CharacterInfo>();
        if (databaseFiles.Length != 0)
        {
            try
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                string prefix = GmWebService.LocalTablePrefix(connection);
                command.CommandText = $"SELECT id,name FROM {prefix}local_entry_characters WHERE account='local' ORDER BY id";
                using var reader = command.ExecuteReader();
                var rows = new List<CharacterInfo>();
                while (reader.Read() && rows.Count < 64)
                {
                    if (reader.GetInt64(0) is >= 1 and <= ushort.MaxValue)
                        rows.Add(new((ushort)reader.GetInt64(0), reader.IsDBNull(1) ? "" : reader.GetString(1)));
                }
                characters = rows.ToArray();
            }
            catch (SqliteException) { /* A running or pre-migration database can be indexed on the next selection. */ }
        }
        var catalog = new Catalog("s7-gm-catalog-v2", DateTimeOffset.UtcNow, client,
            new(Path.GetFileName(pvf), new FileInfo(pvf).Length, indexed.Sha256, equipment, stackable, indexed.CacheHit, indexed.UnnamedCount),
            new(imageFiles.Length, imageFiles.Sum(path => new FileInfo(path).Length)),
            new(databaseFiles.Length, databaseFiles.Sum(path => new FileInfo(path).Length), characters), items, true);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temporary = output + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(catalog, new JsonSerializerOptions(Json) { WriteIndented = true }));
        File.Move(temporary, output, true);
        Console.WriteLine(JsonSerializer.Serialize(new { catalog.Version, catalog.ClientPath, Items = catalog.Items.Length, catalog.Ready }, Json));
        return 0;
    }
}
