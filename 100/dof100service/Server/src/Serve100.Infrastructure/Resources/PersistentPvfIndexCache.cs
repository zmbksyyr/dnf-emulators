using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

/// <summary>Versioned, bounded and replace-atomically persisted PVF list indexes.</summary>
internal static class PersistentPvfIndexCache
{
    private const int Schema = 1;
    private const string Parser = "Serve100.PvfIndex/v1";
    private const long MaximumCacheBytes = 128L * 1024 * 1024;
    private const int MaximumEntries = 1_000_000;
    private const int MaximumPathLength = 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    internal static ResourceIndex? TryLoad(string? directory, string category, int maximumBytes,
        string sourcePath, string directoryFingerprint, string sourceFingerprint)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        var file = CachePath(directory, category, maximumBytes);
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length <= 0 || info.Length > MaximumCacheBytes) return null;
            var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(file), Json);
            if (envelope is null || envelope.Schema != Schema || envelope.Parser != Parser
                || envelope.Category != category || envelope.MaximumBytes != maximumBytes
                || !string.Equals(envelope.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(envelope.DirectoryFingerprint, directoryFingerprint, StringComparison.Ordinal)
                || !string.Equals(envelope.SourceFingerprint, sourceFingerprint, StringComparison.Ordinal)
                || envelope.Entries is null || envelope.Entries.Count > MaximumEntries)
                return null;
            foreach (var pair in envelope.Entries)
            {
                if (pair.Key < 0 || string.IsNullOrWhiteSpace(pair.Value) || pair.Value.Length > MaximumPathLength
                    || pair.Value.Contains('\\') || pair.Value.Split('/').Any(part => part is "" or "." or ".."))
                    return null;
            }
            return new ResourceIndex(sourcePath, envelope.Entries);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or NotSupportedException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    internal static void TrySave(string? directory, string category, int maximumBytes, ResourceIndex index,
        string directoryFingerprint, string sourceFingerprint)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        var file = CachePath(directory, category, maximumBytes);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var envelope = new Envelope(Schema, Parser, category, maximumBytes, index.SourcePath,
                directoryFingerprint, sourceFingerprint, index.Entries.ToDictionary(x => x.Key, x => x.Value));
            var payload = JsonSerializer.Serialize(envelope, Json);
            if (payload.Length > MaximumCacheBytes) return;
            File.WriteAllText(temporary, payload);
            File.Move(temporary, file, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or NotSupportedException or InvalidDataException or ArgumentException)
        {
            // A cache is an optimization.  A read-only runtime directory or a
            // failed replacement must fall back to parsing the PVF in memory.
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    private static string CachePath(string directory, string category, int maximumBytes)
    {
        var root = Path.GetFullPath(directory);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(category + "\n" + maximumBytes.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        return Path.Combine(root, key + ".json");
    }

    private sealed record Envelope(int Schema, string Parser, string Category, int MaximumBytes,
        string SourcePath, string DirectoryFingerprint, string SourceFingerprint,
        Dictionary<long, string> Entries);
}
