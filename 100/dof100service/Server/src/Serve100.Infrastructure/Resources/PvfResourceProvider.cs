using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Infrastructure.Resources;

public sealed record ResourceIndex(string SourcePath, IReadOnlyDictionary<long,string> Entries);

/// <summary>Read-only adapter with a fixed archive identity and bounded shared resource loads.</summary>
public sealed partial class PvfResourceProvider : IResourceProvider
{
    // Bump only when a cached resource shape or parser semantic changes. Ordinary
    // server code edits must keep the prepared-resource cache reusable; binding it
    // to the rebuilt assembly MVID made every small fix re-read the whole PVF.
    public const string PreparationFormat="pvf-prepared-20261230-1";
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string? _clientProfilePath;
    private readonly bool _stableSource;
    private readonly string? _sourceSha256;
    private readonly PvfTextDiskCache? _textDiskCache;
    private readonly PvfPreparationCache? _preparationCache;
    private readonly ResourceCacheSettings _settings;
    private readonly ResourceLoadObserver? _observer;
    private readonly ResourceReadCache<int, string> _texts;
    private readonly ResourceReadCache<(int Entry,string Category),ResourceIndex> _indices=new(64*1024*1024,64,4,
        static value=>value.Entries.Sum(row=>48L+row.Value.Length*2L));
    internal ResourceReadCacheInfo IndexCacheInfo=>_indices.Info;
    private readonly ResourceReadCache<int,string> _commerceTexts=new(2*1024*1024,1,1,static text=>text.Length,2*1024*1024);
    private readonly ResourceReadCache<int,string> _fateAbilityText=new(4*1024*1024,1,1,static text=>text.Length,4*1024*1024);
    internal ResourceReadCacheInfo CommerceTextCacheInfo=>_commerceTexts.Info;
    private volatile PvfArchive? _archive;
    private Lazy<PvfArchive>? _opening;
    private int _readers;
    private volatile bool _closing;
    private bool _disposed;

    public PvfResourceProvider(string path, string? clientProfilePath = null, string? cacheDirectory = null, string? sourceSha256 = null, bool stableSource = false)
        : this(path, clientProfilePath, ResourceCacheSettings.Default, null, cacheDirectory, sourceSha256, stableSource) { }

    internal PvfResourceProvider(string path, string? clientProfilePath, ResourceCacheSettings settings,
        ResourceLoadObserver? observer = null, string? cacheDirectory = null, string? sourceSha256 = null, bool stableSource = false)
    {
        _path = path;
        _stableSource=stableSource;_sourceSha256=sourceSha256;
        _clientProfilePath = clientProfilePath;
        if(!string.IsNullOrWhiteSpace(cacheDirectory)&&!string.IsNullOrWhiteSpace(sourceSha256))
        {
            string Fingerprint(string? file)=>file is not null&&File.Exists(file)
                ?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))):"<MISSING>";
            string identity=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",
                PreparationFormat,sourceSha256.ToUpperInvariant(),Fingerprint(clientProfilePath),
                Fingerprint(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,"sk.dat")),
                CultureInfo.CurrentCulture.Name))));
            _textDiskCache=new(cacheDirectory,identity);
            _preparationCache=new(cacheDirectory,identity);
        }
        _settings = settings;
        _observer = observer;
        _texts = new(settings.TextCharacters, settings.TextEntries, settings.TextLoads,
            static text => text.Length, settings.MaximumTextCharacters);
    }

    internal T Cached<T>(string category,string key,Func<T> factory) where T:class
    {
        if(_preparationCache is null)return factory();
        using var read=Acquire();SourceCurrent(read.Archive);
        T value=_preparationCache.Cached(category,key,factory);
        SourceCurrent(read.Archive);return value;
    }
    public void FlushPreparationCache()
    {
        if(_preparationCache is null)return;
        using var read=Acquire();SourceCurrent(read.Archive);_preparationCache.Flush();SourceCurrent(read.Archive);
    }
    /// <summary>Drops the serialized startup rows; later preparation parses the PVF directly.</summary>
    public void ReleasePreparationCache()=>_preparationCache?.Release();
    public string PreparationCacheSkipped=>_preparationCache?.Skipped??"";
    public (int Entries,long Bytes,long Hits,long Misses) PreparationCacheInfo=>_preparationCache?.Info??default;

    internal ResourceProviderCacheInfo CacheInfo
    {
        get
        {
            PvfArchive? archive;
            int readers;
            bool closing, closed;
            lock (_gate) { archive = _archive; readers = _readers; closing = _closing; closed = _disposed; }
            return new(_texts.Info, archive?.ChunkCacheInfo ?? default, readers, closing, closed);
        }
    }

    public (double Archive,double ParsedCache,double TextCache) StartupMilliseconds {get;private set;}
    private PvfArchive OpenArchive()
    {
        _observer?.Opening?.Invoke();
        var archive = new PvfArchive(_settings, _observer?.Chunk, _stableSource);
        try
        {
            double archiveMs=0,parsedMs=0,textMs=0;
            static double Measure(Action work){var timer=System.Diagnostics.Stopwatch.StartNew();work();return timer.Elapsed.TotalMilliseconds;}
            // This handle denies writes from before hashing until the archive holds its own handle,
            // so the hashed bytes are the opened bytes even though both run together.
            bool verify=_stableSource&&!string.IsNullOrWhiteSpace(_sourceSha256);string? actualSha256=null;
            using var source=verify?new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan):null;
            // All four jobs have one provider owner and finish before publication.
            // Parallel.Invoke joins every job on success or failure; nothing outlives opening.
            try
            {
                Parallel.Invoke(new ParallelOptions {MaxDegreeOfParallelism=4},
                    ()=>archiveMs=Measure(()=>archive.Load(_path,_clientProfilePath)),
                    ()=>parsedMs=Measure(()=>_preparationCache?.WarmUp()),
                    ()=>textMs=Measure(()=>_textDiskCache?.WarmUp()),
                    ()=>{if(source is not null)actualSha256=Convert.ToHexString(SHA256.HashData(source));});
            }
            catch(AggregateException error) when(error.InnerExceptions.Count==1)
            {System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerExceptions[0]).Throw();throw;}
            StartupMilliseconds=(archiveMs,parsedMs,textMs);
            // Bind cached facts to the opened bytes, including a change after preflight hashing.
            if(verify&&!string.Equals(actualSha256,_sourceSha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException("PVF changed between integrity check and archive opening");
            lock (_gate) _archive = archive;
            return archive;
        }
        catch { archive.Dispose(); throw; }
    }

    // A lease covers metadata lookup, raw copying, decoding and a cached hit alike.
    // Dispose first closes admission, then waits for leases before releasing the handle.
    private ReadLease Acquire()
    {
        // Count the reader before checking admission: Dispose closes first and then waits for the count.
        Interlocked.Increment(ref _readers);
        if (_closing) { Release(); throw new ObjectDisposedException(GetType().FullName); }
        if (_archive is { } opened) return new(this, opened);
        Lazy<PvfArchive> opening;
        lock (_gate)
        {
            opening = _opening ??= new(OpenArchive, LazyThreadSafetyMode.ExecutionAndPublication);
        }
        try { return new(this, opening.Value); }
        catch
        {
            lock (_gate) { if (ReferenceEquals(_opening, opening)) _opening = null; }
            Release();
            throw;
        }
    }

    private void Release()
    {
        // Only a closing provider waits for readers. Waking the gate on every read serialized all catalogs.
        if (Interlocked.Decrement(ref _readers) == 0 && _closing)
            lock (_gate) Monitor.PulseAll(_gate);
    }

    private sealed class ReadLease(PvfResourceProvider owner, PvfArchive archive) : IDisposable
    {
        public PvfArchive Archive { get; } = archive;
        public void Dispose() => owner.Release();
    }

    private static void Budget(int maximumBytes)
    {
        if (maximumBytes is < 0 or > 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
    }

    private static void SourceCurrent(PvfArchive archive)
    {
        if (!archive.IsSourceCurrent()) throw new IOException("PVF changed while open; restart the resource provider");
    }

    private static int Entry(PvfArchive archive, string resourcePath, int maximumBytes)
    {
        SourceCurrent(archive);
        int index = archive.Find(resourcePath.Replace('\\', '/'));
        if (index < 0) throw new FileNotFoundException("PVF resource not found", resourcePath);
        var entry = archive.Items[index];
        if (entry.DataSize < 0 || entry.DataSize > maximumBytes) throw new InvalidDataException("PVF file exceeds read budget");
        return index;
    }

    private static byte[] Raw(PvfArchive archive, int index)
    {
        byte[] bytes = archive.ReadRaw(index);
        if (bytes.Length != archive.Items[index].DataSize) throw new InvalidDataException("PVF entry boundaries invalid");
        SourceCurrent(archive);
        return bytes;
    }

    private string Text(PvfArchive archive, int index, int maximumCharacters)
    {
        string result = _texts.Get(index, () =>
        {
            if (_textDiskCache?.TryRead(index, maximumCharacters, out var cached) == true)
                return cached;
            _observer?.Text?.Invoke(index);
            string text = archive.DecodeText(Raw(archive, index), archive.Items[index].DataType);
            SourceCurrent(archive);
            _textDiskCache?.TryWrite(index, text, maximumCharacters);
            return text;
        });
        SourceCurrent(archive);
        return result;
    }

    /// <summary>把 PVF 文本里的本地化引用（&lt;table::key&gt;）解析成显示名；非引用原样返回。</summary>
    public string LocalizedText(string value)
    {
        using var read = Acquire();
        return Serve100.Infrastructure.Resources.NativePvf100.NativePvf100.LocalizedStrings.Resolve(read.Archive,value);
    }
    public ResourceProbe Probe(string resourcePath)=>Cached("probe",resourcePath,()=>ProbeCore(resourcePath));
    private ResourceProbe ProbeCore(string resourcePath)
    {
        using var read = Acquire();
        var archive = read.Archive;
        byte[] bytes = Raw(archive, Entry(archive, resourcePath, 1024 * 1024));
        return new(archive.Format, archive.FileCount, resourcePath, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
    }
    public byte[] Read(string resourcePath, int maximumBytes)
    {
        Budget(maximumBytes);
        using var read = Acquire();
        return Raw(read.Archive, Entry(read.Archive, resourcePath, maximumBytes));
    }
    public string ReadText(string resourcePath,int maximumBytes)
    {
        Budget(maximumBytes);
        using var read = Acquire();
        return Text(read.Archive, Entry(read.Archive, resourcePath, maximumBytes), maximumBytes);
    }
    internal string ReadDungeonMapText(string resourcePath,int maximumBytes)
    {
        Budget(maximumBytes);
        // The caller resolves this path through the map index; newer maps also live under n_map/.
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,resourcePath,maximumBytes);
        string text=archive.DecodeDungeonMapTextBounded(Raw(archive,index),archive.Items[index].DataType,checked((int)Math.Min(int.MaxValue,_settings.MaximumTextCharacters)));
        SourceCurrent(archive);return text;
    }
    internal ImmutableArray<long> ReadExperienceThresholds(int maximumBytes)
    {
        Budget(maximumBytes);
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,"character/exptable.tbl",maximumBytes);
        byte[] raw=Raw(archive,index);
        var rows=archive.Items[index].DataType==1
            ? PvfArchive.DecodeExperienceThresholds(raw)
            : LocalProgressionCatalog.ParseThresholds(archive.DecodeText(raw,archive.Items[index].DataType));
        SourceCurrent(archive);
        return rows;
    }
    // The matching100 commerce directory and equipment index exceed the ordinary
    // caller budget. Only startup catalog owners use these exact, bounded paths.
    // Public Read/ReadText/ReadIndex retain their1MiB admission contract.
    internal string ReadCommerceText(string resourcePath)
    {
        string path=resourcePath.Replace('\\','/');
        if(!path.Equals("etc/(r)cerashop.etc",StringComparison.OrdinalIgnoreCase))return ReadText(path,1024*1024);
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,2*1024*1024);
        string text=_commerceTexts.Get(index,()=>
        {
            _observer?.Text?.Invoke(index);
            string result=archive.DecodeTextBounded(Raw(archive,index),archive.Items[index].DataType,2*1024*1024);
            SourceCurrent(archive);return result;
        });
        SourceCurrent(archive);
        return text;
    }
    public ResourceIndex ReadCommerceIndex(string category)
        =>ReadIndexCore(category,category.Equals("equipment",StringComparison.OrdinalIgnoreCase)?4*1024*1024:1024*1024);
    internal IReadOnlyList<LocalItemRequirementToken> ReadWeaponRequirementTokens(string path)
    {
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,1024*1024);
        if(archive.Items[index].DataType!=1)throw new InvalidDataException("Weapon qualification requires native script tokens");
        byte[] raw=Raw(archive,index);
        var tokens=DecodeWeaponRequirementTokens(raw,archive.ResolveString);
        SourceCurrent(archive);return tokens;
    }
    internal static IReadOnlyList<LocalItemRequirementToken> DecodeWeaponRequirementTokens(byte[] raw,Func<int,string> resolve)
    {
        if(raw.Length%5!=0)throw new InvalidDataException("Truncated weapon qualification tokens");
        var tokens=new LocalItemRequirementToken[raw.Length/5];
        for(int at=0;at<raw.Length;at+=5)
        {
            byte type=raw[at];int value=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
            tokens[at/5]=new(type,value,type is 3 or 6?resolve(value):null);
        }
        return tokens;
    }
    private const string FateAbilityPath="live/event/chn/2021/0914_decisionsuntodestiny2/etc/decisionsuntodestinyability.co";
    internal string ReadFateAbilityText()
    {
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,FateAbilityPath,2*1024*1024);
        string text=_fateAbilityText.Get(index,()=>
        {
            _observer?.Text?.Invoke(index);
            string result=archive.DecodeTextBounded(Raw(archive,index),archive.Items[index].DataType,4*1024*1024);
            SourceCurrent(archive);return result;
        });
        SourceCurrent(archive);return text;
    }
    internal ResourceProbe ProbeFateAbility()
    {
        using var read=Acquire();var archive=read.Archive;
        byte[] bytes=Raw(archive,Entry(archive,FateAbilityPath,2*1024*1024));
        return new(archive.Format,archive.FileCount,FateAbilityPath,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)));
    }
    internal ResourceIndex ReadFatePortalIndex()
    {
        const string path="list/passiveobject.lst";
        int[] objectIds=[490020148,109055638,72231];
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,1024*1024);
        if(archive.Items[index].DataType!=1)throw new InvalidDataException("Activity portal index must use native path tokens");
        byte[] raw=Raw(archive,index);
        if(raw.Length%5!=0)throw new InvalidDataException("Truncated activity portal index");
        var selected=ImmutableDictionary.CreateBuilder<long,string>();
        for(int at=0;at+10<=raw.Length;at+=5)
        {
            if(raw[at]!=0 || raw[at+5] is not (6 or 8))continue;
            int id=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
            if(objectIds.Contains(id))
            {
                string entry=archive.ResolveString(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+6)));
                if(entry.Length==0 || !selected.TryAdd(id,IndexPath("passiveobject",true,entry)))throw new InvalidDataException("Activity portal index is empty or ambiguous");
            }
            at+=5;
        }
        if(selected.Count!=objectIds.Length)throw new InvalidDataException("Activity passive object is absent from native index");
        SourceCurrent(archive);return new(path,selected.ToImmutable());
    }
    internal ResourceIndex ReadIndependentDropIndex()
    {
        const string path="etc/independentdrop.lst";
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,1024*1024);
        IReadOnlyDictionary<long,string> entries;
        if(archive.Items[index].DataType==1)entries=DecodeIndependentDropIndex(Raw(archive,index),archive.ResolveString);
        else
        {
            string text=Text(archive,index,1024*1024);var rows=new Dictionary<long,string>();int consumed=0;
            foreach(Match row in Regex.Matches(text,@"\G\s*(\d+)\s+`([^`]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            {
                if(!int.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int id)
                    ||rows.Count>=4096||!rows.TryAdd(id,IndependentDropPath(row.Groups[2].Value)))
                    throw new InvalidDataException("Independent-drop external index identity is invalid");
                consumed=row.Index+row.Length;
            }
            if(!string.IsNullOrWhiteSpace(text[consumed..]))throw new InvalidDataException("Independent-drop external index has trailing data");
            entries=rows.ToFrozenDictionary();
        }
        SourceCurrent(archive);return new(path,entries); // Empty is valid for this version.
    }
    internal static IReadOnlyDictionary<long,string> DecodeIndependentDropIndex(byte[] raw,Func<int,string> resolve)
    {
        if(raw.Length%10!=0||raw.Length/10>4096)throw new InvalidDataException("Independent-drop external index is truncated or exceeds capacity");
        var rows=new Dictionary<long,string>();
        for(int at=0;at<raw.Length;at+=10)
        {
            int id=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
            if(raw[at]!=0||raw[at+5] is not (6 or 8)||id<0)
                throw new InvalidDataException("Independent-drop external index token is invalid");
            string path=IndependentDropPath(resolve(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+6))));
            if(!rows.TryAdd(id,path))throw new InvalidDataException("Independent-drop external index repeats an identity");
        }
        return rows.ToFrozenDictionary();
    }
    private static string IndependentDropPath(string value)
    {
        string path=value.Replace('\\','/');
        if(!path.StartsWith("etc/",StringComparison.OrdinalIgnoreCase))path="etc/"+path;
        if(!path.StartsWith("etc/independentdrop/",StringComparison.OrdinalIgnoreCase)
            ||path.Split('/').Any(part=>part.Length==0||part is "." or ".."||part.Contains(':')))
            throw new InvalidDataException("Independent-drop external path is outside its resource directory");
        return path;
    }
    public ResourceIndex ReadIndex(string category,int maximumBytes)
    {
        Budget(maximumBytes);
        return ReadIndexCore(category,maximumBytes);
    }
    private ResourceIndex ReadIndexCore(string category,int maximumBytes)
    {
        if(string.IsNullOrEmpty(category) || category.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new ArgumentException("PVF index category must be a single resource name",nameof(category));
        using var read = Acquire();
        var archive = read.Archive;
        {
            bool fullPaths=archive.Find($"list/{category}.lst")>=0;
            string sourcePath=fullPaths?$"list/{category}.lst":$"{category}/{category}.lst";
            int index = Entry(archive, sourcePath, maximumBytes);
            var result=_indices.Get((index,category),()=>ReadIndexEntries(archive,index,category,sourcePath,fullPaths,maximumBytes));
            SourceCurrent(archive);return result;
        }
    }
    private ResourceIndex ReadIndexEntries(PvfArchive archive,int index,string category,string sourcePath,bool fullPaths,int maximumBytes)
    {
            int dataType=archive.Items[index].DataType;
            // Native startup indexes are lookup snapshots, not persistent mutable trees.
            // Build once and freeze; large PVF indexes have triggered a runtime failure
            // in ImmutableDictionary.Builder on the target Windows environment.
            var entries=new Dictionary<long,string>();
            if(dataType==1)
            {
                byte[] raw = Raw(archive, index);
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
                foreach(Match row in Regex.Matches(Text(archive,index,maximumBytes),"(-?\\d+)\\s+`([^`]+)`"))
                {
                    long id=long.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
                    if(id<0 && category.Equals("monster",StringComparison.OrdinalIgnoreCase))id=unchecked((uint)id);
                    entries.TryAdd(id,IndexPath(category,fullPaths,row.Groups[2].Value));
                }
            }
            if(entries.Count==0)throw new InvalidDataException("PVF list has no index entries: "+sourcePath);
            SourceCurrent(archive);
            return new(sourcePath,entries.ToFrozenDictionary());
    }
    private static string IndexPath(string category,bool fullPaths,string path)
    {
        string entry=path.Replace('\\','/');
        return fullPaths || entry.StartsWith(category+"/",StringComparison.OrdinalIgnoreCase)?entry:category+"/"+entry;
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closing)
            {
                while (!_disposed) Monitor.Wait(_gate);
                return;
            }
            _closing = true;
        }
        try
        {
            _indices.Dispose();
            _texts.Dispose();
            _commerceTexts.Dispose();
            _fateAbilityText.Dispose();
            _textDiskCache?.Dispose();
            PvfArchive? archive;
            lock (_gate) archive = _archive;
            archive?.DrainChunkReads();
            lock (_gate) { while (Volatile.Read(ref _readers) != 0) Monitor.Wait(_gate); archive = _archive; }
            _preparationCache?.Dispose();
            archive?.Dispose();
        }
        finally { lock (_gate) { _disposed = true; Monitor.PulseAll(_gate); } }
    }
}
