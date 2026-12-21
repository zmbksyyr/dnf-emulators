using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Durable delivery intents, not a second player-asset store. Only the normal game owner grants assets.</summary>
public sealed class LocalGmMailOutbox(string root)
{
    public sealed record Entry(LocalGmMailGrantCommand Intent, string State, DateTimeOffset Created, string ResourceHash,
        string? Result = null, bool WebOperator = false);
    private readonly string directory = Path.Combine(Path.GetFullPath(root), "runtime", "gm-mail-outbox");
    private string FilePath(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
    private static void Validate(LocalGmMailGrantCommand intent)
    {
        if (intent.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(intent.Account) || intent.Account.Length > 64 || intent.Character == 0 || intent.TemplateId == 0
            || intent.Count is 0 or > 1_000_000 || string.IsNullOrWhiteSpace(intent.Reason)
            || intent.Reason.Length > 256 || intent.Reason.Any(char.IsControl)) throw new InvalidDataException("Invalid mail intent");
    }
    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        return new(Path.Combine(directory, "writer.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }
    public Entry? Read(Guid id)
    {
        string path = FilePath(id);
        if (!File.Exists(path)) return null;
        // Complete swaps a fully flushed file into place. Readers may finish the prior
        // version without blocking that atomic rename on Windows.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length > 16384) throw new InvalidDataException("Mail intent exceeds size limit");
        var entry = JsonSerializer.Deserialize<Entry>(input) ?? throw new InvalidDataException("Mail intent is absent");
        Validate(entry.Intent);
        if (entry.ResourceHash is not { Length: 64 } || !entry.ResourceHash.All(Uri.IsHexDigit)) throw new InvalidDataException("Mail resource identity is absent");
        if (entry.Intent.OperationId != id) throw new InvalidDataException("Mail intent identity differs");
        return entry;
    }
    public Entry Enqueue(LocalGmMailGrantCommand intent, string resourceHash, bool webOperator = false)
    {
        Validate(intent);
        if (resourceHash.Length != 64 || !resourceHash.All(Uri.IsHexDigit)) throw new InvalidDataException("Mail resource identity is absent");
        using var lease = Lock();
        if (Read(intent.OperationId) is { } existing)
        {
            if (existing.Intent != intent || existing.ResourceHash != resourceHash || existing.WebOperator != webOperator)
                throw new InvalidDataException("Mail operation conflicts with its saved intent");
            return existing;
        }
        if (Pending().Take(1000).Count() >= 1000) throw new InvalidDataException("离线待投递邮件已达 1000 封，请先上线处理。");
        var entry = new Entry(intent, "Queued", DateTimeOffset.UtcNow, resourceHash, WebOperator: webOperator);
        Save(entry); return entry;
    }
    public IEnumerable<Entry> Pending()
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) && Read(id) is { State: "Queued" } entry)
                yield return entry;
    }
    public void Complete(LocalGmMailGrantCommand intent, string state, string result)
    {
        using var lease = Lock();
        var previous = Read(intent.OperationId);
        if (previous is null) return;
        if (previous.Intent != intent) throw new InvalidDataException("Mail operation conflicts with its saved intent");
        Save(previous with { State = state, Result = result });
    }
    private void Save(Entry entry)
    {
        string path = FilePath(entry.Intent.OperationId), temporary = path + ".tmp";
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entry);
            using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { output.Write(bytes); output.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
