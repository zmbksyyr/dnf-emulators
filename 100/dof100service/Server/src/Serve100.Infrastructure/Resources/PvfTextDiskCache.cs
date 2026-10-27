using System.Buffers.Binary;
using System.Text;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Persistent text cache for one PVF identity.
///
/// The cache is an append-only length-prefixed file rather than one file per
/// PVF entry. A PVF contains tens of thousands of small text resources; a
/// directory with one file per entry makes the next startup spend more time in
/// filesystem metadata and antivirus scans than in PVF decoding. The index is
/// loaded once and all subsequent reads are memory-only.
/// </summary>
internal sealed class PvfTextDiskCache : IDisposable
{
    private static readonly byte[] Header = "S9A1PVFTEXT2\0"u8.ToArray();
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<int, string> _texts = new();
    private FileStream? _append;
    private int _pendingWrites;
    private bool _loaded;
    private bool _disposed;

    public PvfTextDiskCache(string cacheDirectory, string sourceSha256) =>
        _path = Path.Combine(cacheDirectory, "pvf-text-v2", sourceSha256.ToUpperInvariant() + ".bin");

    public bool TryRead(int index, int maximumCharacters, out string text)
    {
        lock (_gate)
        {
            text = "";
            if (index < 0 || maximumCharacters < 0 || _disposed) return false;
            EnsureLoaded();
            if (!_texts.TryGetValue(index, out var cached) || cached.Length > maximumCharacters)
            {
                text = "";
                return false;
            }
            text = cached;
            return true;
        }
    }

    public void TryWrite(int index, string text, int maximumCharacters)
    {
        if (index < 0 || text.Length > maximumCharacters) return;
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                EnsureLoaded();
                if (_texts.ContainsKey(index)) return;
                EnsureAppendStream();
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                Span<byte> record = stackalloc byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(record, index);
                BinaryPrimitives.WriteInt32LittleEndian(record[4..], bytes.Length);
                _append!.Write(record);
                _append.Write(bytes, 0, bytes.Length);
                _texts.Add(index, text);
                // Flush in bounded batches. Flushing every tiny PVF entry
                // turns one sequential cache file into thousands of small
                // kernel writes and defeats the single-file layout.
                if (++_pendingWrites >= 256)
                {
                    _append.Flush(flushToDisk: false);
                    _pendingWrites = 0;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(_path)) return;
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                64 * 1024, FileOptions.SequentialScan);
            if (stream.Length < Header.Length) return;
            Span<byte> header = stackalloc byte[Header.Length];
            try { stream.ReadExactly(header); } catch (EndOfStreamException) { return; }
            if (!header.SequenceEqual(Header)) return;
            Span<byte> record = stackalloc byte[8];
            while (stream.Position < stream.Length)
            {
                try { stream.ReadExactly(record); } catch (EndOfStreamException) { break; }
                int index = BinaryPrimitives.ReadInt32LittleEndian(record);
                int byteLength = BinaryPrimitives.ReadInt32LittleEndian(record[4..]);
                if (index < 0 || byteLength < 0 || byteLength > 8 * 1024 * 1024 ||
                    stream.Length - stream.Position < byteLength) break;
                byte[] bytes = new byte[byteLength];
                try { stream.ReadExactly(bytes); } catch (EndOfStreamException) { break; }
                _texts[index] = Encoding.UTF8.GetString(bytes);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void EnsureAppendStream()
    {
        if (_append is not null) return;
        string? parent = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        _append = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (_append.Length == 0)
        {
            _append.Write(Header, 0, Header.Length);
            _append.Flush(flushToDisk: false);
        }
        _append.Position = _append.Length;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _append?.Flush(flushToDisk: false); } catch (IOException) { }
            _append?.Dispose();
            _append = null;
            _texts.Clear();
        }
    }
}
