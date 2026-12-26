using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.GameWorld.NativePvf100;

record struct Sprite(string Path, int Frame);
static class Catalog
{
    public static Dictionary<Sprite,List<long>> Read(string pvfPath, string items)
    {
        // A pet, a skin and a stackable can share a numeric ID.
        using var doc = JsonDocument.Parse(File.ReadAllBytes(items));
        var wanted = doc.RootElement.GetProperty("items").EnumerateArray()
            .Where(p => p.GetProperty("id").GetInt32() > 0)
            .Select(p => IconFile.Key(p.GetProperty("id").GetInt32(), p.GetProperty("kind").GetString()!)).ToHashSet();
        var result = new Dictionary<Sprite,List<long>>();
        using var pvf = PvfArchive.Open(pvfPath);
        var record = new Regex(@"(\d+)\s+`([^`]+)`", RegexOptions.CultureInvariant);
        var icon = new Regex(@"\[icon\]\s*`([^`]+\.img)`\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var species = new Regex(@"\[creature species\]\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var pets = new Dictionary<int,Sprite>();
        var ambiguous = new HashSet<int>();
        int errors = 0, hits = 0;
        foreach (var family in new[] { "stackable", "equipment", "creature", "skin" })
        {
            int list = pvf.Find("list/" + family + ".lst");
            if (list < 0) continue;
            int start = hits;
            foreach (Match row in record.Matches(pvf.ReadText(list)))
            {
                if (!int.TryParse(row.Groups[1].Value, out int id)) continue;
                long key = IconFile.Key(id, family);
                if (!wanted.Contains(key)) continue;
                int n = pvf.Find(row.Groups[2].Value.Replace('\\','/'));
                if (n < 0) continue;
                string script;
                try { script = pvf.ReadText(n); }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or IOException or IndexOutOfRangeException)
                { errors++; continue; }
                var match = icon.Match(script);
                if (!match.Success || !int.TryParse(match.Groups[2].Value, out int frame)) continue;
                var sprite = new Sprite(match.Groups[1].Value.Trim().Replace('\\','/').ToLowerInvariant(),frame);
                if (family == "equipment" && script.Contains("[creature species]",StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(species.Match(script).Groups[1].Value,out int pet))
                {
                    if (!pets.TryAdd(pet,sprite) && pets[pet] != sprite) ambiguous.Add(pet);
                }
                if (!result.TryGetValue(sprite, out var keys)) result[sprite] = keys = new List<long>();
                keys.Add(key);
                wanted.Remove(key);
                hits++;
            }
            Console.WriteLine($"{family}: {hits-start:N0} entries, {result.Count:N0} unique frames so far");
        }
        // .cre records usually refer to an inventory graphic via a matching .equ.
        // Only use explicit species links with one unambiguous graphic.
        int linked = 0;
        foreach (var (id,sprite) in pets)
        {
            long key = IconFile.Key(id,"creature");
            if (ambiguous.Contains(id) || !wanted.Remove(key)) continue;
            result[sprite].Add(key);
            linked++; hits++;
        }
        Console.WriteLine($"Linked {linked:N0} creature icons");
        Console.WriteLine($"PVF: {hits:N0} matches, {wanted.Count:N0} without icon, {errors} unreadable entries");
        if (!pvf.IsSourceCurrent()) throw new IOException("生成期间 PVF 已改变，请重试。");
        return result;
    }
}
