using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public sealed record GmCatalogItem(uint Id, string Kind, string Group, string Path, string Name,
    int Level=0, int Rarity=0, string Jobs="all", string IconPath="", int IconIndex=0, long SetId=-1);
public sealed record GmCatalogResult(string Sha256, bool CacheHit, GmCatalogItem[] Items, int UnnamedCount);

/// <summary>A replaceable, read-only resource projection. Character and mailbox state never enter this cache.</summary>
public static class GmItemCatalog
{
    private const int MaximumItems = 600_000;
    private const long MaximumFileBytes = 256L * 1024 * 1024, MaximumCharacters = 64L * 1024 * 1024;
    private sealed record Snapshot(int Version, string Source, string Profile, Guid Parser, GmCatalogItem[] Items);

    public static async Task<GmCatalogResult> LoadAsync(string pvf, string? profile, string cachePath,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath))!);
        // One writer per cache. Readers never see partially written JSON; keep only the current PVF index.
        using var lease = new FileStream(cachePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var source = new FileStream(pvf, FileMode.Open, FileAccess.Read, FileShare.Read);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken));
        using var profileSource = profile is null ? null : new FileStream(profile, FileMode.Open, FileAccess.Read, FileShare.Read);
        string profileHash = profileSource is null ? "" : Convert.ToHexString(await SHA256.HashDataAsync(profileSource, cancellationToken));
        // Version 3 owns the projection schema; unrelated assembly edits must not
        // invalidate the 293k-row item index.
        Guid parser = new(3,0,0,0,0,0,0,0,0,0,0);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length <= MaximumFileBytes)
        {
            try
            {
                await using var input = File.OpenRead(cachePath);
                var saved = await JsonSerializer.DeserializeAsync<Snapshot>(input, cancellationToken: cancellationToken);
                if (saved is { Version: 3, Items: { Length: > 0 and <= MaximumItems } } && saved.Source == hash && saved.Profile == profileHash
                    && saved.Parser == parser && saved.Items.All(i => i is not null && i.Name is not null
                        && i.Name.Length <= 4096 && i.Path is { Length: <= 2048 } && i.Group is not null && i.Kind is "equipment" or "stackable")
                    && saved.Items.Sum(i => (long)i.Name.Length + i.Path.Length) <= MaximumCharacters)
                    return new(hash, true, saved.Items, saved.Items.Count(i => i.Name.Length == 0));
            }
            catch (JsonException) { /* A damaged disposable cache is rebuilt from the PVF. */ }
        }

        using var resources = new PvfResourceProvider(pvf, profile);
        var rows = new List<GmCatalogItem>();
        long characters = 0;
        foreach (string kind in new[] { "equipment", "stackable" })
        foreach (var entry in resources.ReadCommerceIndex(kind).Entries.OrderBy(e => e.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rows.Count >= MaximumItems || entry.Value.Length > 2048)
                throw new InvalidDataException("GM item index exceeds its resource capacity");
            string name = "";
            int level = 1;
            int rarity = 0;
            string jobs = "all";
            string iconPath = "";
            int iconIndex = 0;
            long setId = -1;
            string? group = null;
            try
            {
                var script = new GiftResourceScript(resources.ReadText(entry.Value, 1024 * 1024));
                string raw = script.Section("name").Trim();
                if (raw.Length >= 2 && raw[0] == '`' && raw[^1] == '`') raw = raw[1..^1];
                name = resources.LocalizedText(raw).Trim();
                if (name.StartsWith('<') && name.Contains("::", StringComparison.Ordinal)) name = "";
                if (name.Length > 4096) name = "";
                level = ParseNumber(script.Section("minimum level"), 1);
                rarity = ParseNumber(script.Section("rarity"), 0);
                jobs = NormalizeJobs(script.Section("usable job"));
                group = kind == "equipment" ? "装备" : StackableType(script.Section("stackable type"));
                var icon = ParseIcon(script.Section("icon"));
                iconPath=icon.Path; iconIndex=icon.Index;
                if(kind=="equipment")
                {
                    var part=Regex.Match(script.Section("part set index"),@"-?\d+");
                    if(part.Success&&long.TryParse(part.Value,out long parsed)&&parsed>0)setId=parsed;
                }
            }
            catch (FileNotFoundException) { /* Retired list entries remain searchable by ID/path. */ }
            catch (InvalidDataException) { /* Unsupported names do not prevent other items being searched. */ }
            characters += name.Length + entry.Value.Length;
            if (characters > MaximumCharacters) throw new InvalidDataException("GM item index text exceeds its resource capacity");
            rows.Add(new(checked((uint)entry.Key), kind, group ?? (kind == "equipment" ? "装备" : "道具 / 材料"),
                entry.Value, name, level, rarity, jobs, iconPath, iconIndex, setId));
        }
        var items = rows.OrderBy(i => i.Id).ThenBy(i => i.Kind, StringComparer.Ordinal).ToArray();
        string temporary = cachePath + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(output, new Snapshot(3, hash, profileHash, parser, items), cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (new FileInfo(temporary).Length > MaximumFileBytes) throw new InvalidDataException("GM item index file exceeds its resource capacity");
            File.Move(temporary, cachePath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new(hash, false, items, items.Count(i => i.Name.Length == 0));
    }

    private static int ParseNumber(string text, int fallback)
        => int.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int value) ? value : fallback;

    private static string NormalizeJobs(string section)
    {
        var labels = Regex.Matches(section, @"\[([^\]]+)\]")
            .Select(match => match.Groups[1].Value.Trim().ToLowerInvariant())
            .Where(label => label.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        return labels.Length == 0 || labels.Contains("all", StringComparer.Ordinal) ? "all" : string.Join(',', labels);
    }

    private static (string Path,int Index) ParseIcon(string section)
    {
        var match=Regex.Match(section,@"`([^`]+\.img)`\s+(-?\d+)",RegexOptions.IgnoreCase);
        if(!match.Success||match.Groups[1].Value.Length>2048)return("",0);
        string path=match.Groups[1].Value.Replace('\\','/').Trim().TrimStart('/').ToLowerInvariant();
        if(path.Contains("..",StringComparison.Ordinal)||path.Contains(':'))return("",0);
        return int.TryParse(match.Groups[2].Value,out int index)&&index is >=0 and <=100000?(path,index):("",0);
    }

    private static string? StackableType(string section)
    {
        var match = Regex.Match(section, @"^`\[([^\]]+)\]`");
        return match.Success ? match.Groups[1].Value : null;
    }
}
