using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Infrastructure.Resources;

public sealed record ResourceIndex(string SourcePath, IReadOnlyDictionary<long,string> Entries);

/// <summary>Adapter around the read-only parser pinned to fae508c; shared assets stay external.</summary>
public sealed class PvfResourceProvider(string path, string? clientProfilePath = null) : IResourceProvider
{
    private readonly object _gate = new();
    private PvfArchive? _archive;
    private bool _disposed;
    private PvfArchive Archive()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_archive is not null) return _archive;
        var archive = new PvfArchive();
        try { archive.Load(path, clientProfilePath); _archive = archive; return archive; }
        catch { archive.Dispose(); throw; }
    }
    public ResourceProbe Probe(string resourcePath)
    {
        lock (_gate)
        {
            var archive = Archive(); byte[] bytes = Read(resourcePath, 1024 * 1024);
            return new(archive.Format, archive.FileCount, resourcePath, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        }
    }
    public byte[] Read(string resourcePath, int maximumBytes)
    {
        if (maximumBytes is < 0 or > 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        lock (_gate)
        {
            var archive = Archive();
            if (!archive.IsSourceCurrent()) throw new IOException("PVF changed while open; restart the resource provider");
            int index = archive.Find(resourcePath);
            if (index < 0) throw new FileNotFoundException("PVF resource not found", resourcePath);
            var entry = archive.Items[index];
            if (entry.DataSize < 0 || entry.DataSize > maximumBytes) throw new InvalidDataException("PVF file exceeds read budget");
            byte[] bytes = archive.ReadRaw(index);
            if (bytes.Length != entry.DataSize) throw new InvalidDataException("PVF entry boundaries invalid");
            return bytes;
        }
    }
    public string ReadText(string resourcePath,int maximumBytes)
    {
        lock(_gate)
        {
            var archive=Archive();
            byte[] raw=Read(resourcePath,maximumBytes);
            return archive.DecodeText(raw,archive.Items[archive.Find(resourcePath)].DataType);
        }
    }
    public ResourceIndex ReadIndex(string category,int maximumBytes)
    {
        if(string.IsNullOrEmpty(category) || category.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new ArgumentException("PVF index category must be a single resource name",nameof(category));
        if(maximumBytes is <0 or >1024*1024)throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        lock(_gate)
        {
            var archive=Archive();
            bool fullPaths=archive.Find($"list/{category}.lst")>=0;
            string sourcePath=fullPaths?$"list/{category}.lst":$"{category}/{category}.lst";
            byte[] raw=Read(sourcePath,maximumBytes);
            int dataType=archive.Items[archive.Find(sourcePath)].DataType;
            var entries=ImmutableDictionary.CreateBuilder<long,string>();
            if(dataType==1)
            {
                // fae508c ResourceCatalog.ParseNativeList: these are raw path
                // references, never localized strings produced by DecodeText.
                if(raw.Length%5!=0)throw new InvalidDataException("Truncated native PVF list token");
                for(int at=0;at+10<=raw.Length;at+=5)
                {
                    if(raw[at]!=0 || raw[at+5] is not (6 or 8))continue;
                    long id=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
                    if(id<0 && category.Equals("monster",StringComparison.OrdinalIgnoreCase))id=unchecked((uint)id);
                    string entry=archive.ResolveString(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+6)));
                    if(entry.Length==0)throw new InvalidDataException("Native PVF list contains an empty path");
                    entries.TryAdd(id,IndexPath(category,fullPaths,entry));
                    at+=5;
                }
            }
            else
            {
                foreach(Match row in Regex.Matches(archive.DecodeText(raw,dataType),"(-?\\d+)\\s+`([^`]+)`"))
                {
                    long id=long.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
                    if(id<0 && category.Equals("monster",StringComparison.OrdinalIgnoreCase))id=unchecked((uint)id);
                    entries.TryAdd(id,IndexPath(category,fullPaths,row.Groups[2].Value));
                }
            }
            if(entries.Count==0)throw new InvalidDataException("PVF list has no index entries: "+sourcePath);
            return new(sourcePath,entries.ToImmutable());
        }
    }
    private static string IndexPath(string category,bool fullPaths,string path)
    {
        string entry=path.Replace('\\','/');
        return fullPaths || entry.StartsWith(category+"/",StringComparison.OrdinalIgnoreCase)?entry:category+"/"+entry;
    }
    public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; _archive?.Dispose(); } }
}
