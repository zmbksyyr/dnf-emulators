using System.Text;

namespace Serve100.Infrastructure.Resources;

internal sealed class PvfTextDiskCache
{
    private readonly string _directory;
    public PvfTextDiskCache(string cacheDirectory, string sourceSha256) =>
        _directory = Path.Combine(cacheDirectory, "pvf-text-v1", sourceSha256.ToUpperInvariant());

    public bool TryRead(int index, int maximumCharacters, out string text)
    {
        text = "";
        if (index < 0) return false;
        try
        {
            string path = Path.Combine(_directory, index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".txt");
            if (!File.Exists(path)) return false;
            text = File.ReadAllText(path, Encoding.UTF8);
            if (text.Length > maximumCharacters) { text = ""; return false; }
            return true;
        }
        catch (IOException) { text = ""; return false; }
        catch (UnauthorizedAccessException) { text = ""; return false; }
    }

    public void TryWrite(int index, string text, int maximumCharacters)
    {
        if (index < 0 || text.Length > maximumCharacters) return;
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(_directory);
            string path = Path.Combine(_directory, index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".txt");
            if (File.Exists(path)) return;
            temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: false);
            temporary = null;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { if (temporary is not null) { try { File.Delete(temporary); } catch { } } }
    }
}
