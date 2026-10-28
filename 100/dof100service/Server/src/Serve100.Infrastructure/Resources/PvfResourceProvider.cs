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

/// <summary>Cheap process-local identity for one PVF resource generation.</summary>
public sealed record PvfResourceVersion(string FullPath, long Length, long LastWriteUtcTicks, long Generation)
{
    public string SampleFingerprint { get; init; } = "";

    internal static PvfResourceVersion Read(string path, long generation)
    {
        var info = new FileInfo(Path.GetFullPath(path));
        if (!info.Exists || info.Length <= 0) throw new FileNotFoundException("PVF resource not found", path);
        return new(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks, generation)
        {
            SampleFingerprint = PvfResourceFingerprint.SampleFile(info.FullName)
        };
    }
}

/// <summary>Read-only adapter with a fixed archive identity and bounded shared resource loads.</summary>
public sealed class PvfResourceProvider : IResourceProvider
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string? _clientProfilePath;
    private readonly ResourceCacheSettings _settings;
    private readonly ResourceLoadObserver? _observer;
    private readonly string? _persistentIndexCacheDirectory;
    private readonly ResourceReadCache<(long Generation,int Index), string> _texts;
    private readonly ResourceReadCache<(long Generation,int Index),string> _commerceTexts=new(2*1024*1024,1,1,static text=>text.Length,2*1024*1024);
    private readonly ResourceReadCache<(long Generation,int Index),string> _fateAbilityText=new(4*1024*1024,1,1,static text=>text.Length,4*1024*1024);
    private readonly ResourceReadCache<(long Generation,string Category,int MaximumBytes),ResourceIndex> _indexes=
        new(64*1024*1024,128,4,static index=>Math.Max(1,index.Entries.Count*48L),64*1024*1024);
    internal ResourceReadCacheInfo CommerceTextCacheInfo=>_commerceTexts.Info;
    private PvfArchive? _archive;
    private FileSystemWatcher? _watcher;
    private int _sourceChanged;
    private Lazy<PvfArchive>? _opening;
    private int _readers;
    private long _generation;
    private PvfResourceVersion? _version;
    private bool _reloading;
    private bool _closing;
    private bool _disposed;

    public PvfResourceVersion? CurrentVersion { get { lock (_gate) return _version; } }

    public PvfResourceProvider(string path, string? clientProfilePath = null)
        : this(path, clientProfilePath, ResourceCacheSettings.Default) { }

    /// <summary>
    /// Uses a runtime-owned directory for durable list indexes.  The cache is
    /// optional so tools and tests can continue to use an entirely read-only
    /// PVF without creating sidecar files next to it.
    /// </summary>
    public PvfResourceProvider(string path, string? clientProfilePath, string? persistentIndexCacheDirectory)
        : this(path, clientProfilePath, ResourceCacheSettings.Default, null, persistentIndexCacheDirectory) { }

    internal PvfResourceProvider(string path, string? clientProfilePath, ResourceCacheSettings settings,
        ResourceLoadObserver? observer = null, string? persistentIndexCacheDirectory = null)
    {
        _path = path;
        _clientProfilePath = clientProfilePath;
        _settings = settings;
        _observer = observer;
        _persistentIndexCacheDirectory = string.IsNullOrWhiteSpace(persistentIndexCacheDirectory)
            ? null : Path.GetFullPath(persistentIndexCacheDirectory);
        _texts = new(settings.TextCharacters, settings.TextEntries, settings.TextLoads,
            static text => text.Length, settings.MaximumTextCharacters);
    }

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

    private PvfArchive OpenArchive()
    {
        _observer?.Opening?.Invoke();
        var archive = new PvfArchive(_settings, _observer?.Chunk);
        try
        {
            archive.Load(_path, _clientProfilePath);
            lock (_gate)
            {
                _archive = archive;
                _version = PvfResourceVersion.Read(_path, _generation);
            }
            ArmSourceWatcher();
            return archive;
        }
        catch { archive.Dispose(); throw; }
    }

    // A lease covers metadata lookup, raw copying, decoding and a cached hit alike.
    // Dispose first closes admission, then waits for leases before releasing the handle.
    private ReadLease Acquire()
    {
        Lazy<PvfArchive> opening;
        lock (_gate)
        {
            while (_reloading && !_closing) Monitor.Wait(_gate);
            ObjectDisposedException.ThrowIf(_closing, this);
            _readers++;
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
        lock (_gate) { _readers--; Monitor.PulseAll(_gate); }
    }

    /// <summary>
    /// Atomically switches to a replaced PVF after existing reads drain.
    /// Parsed domain snapshots must be rebuilt by their owner after a version
    /// change; this method only owns archive and resource-cache lifetime.
    /// </summary>
    public bool ReloadIfChanged()
    {
        PvfResourceVersion observed;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            if (_version is null) return false;
            observed = PvfResourceVersion.Read(_path, _generation);
            bool signaled=Interlocked.Exchange(ref _sourceChanged,0)!=0;
            if (observed.Length == _version.Length && observed.LastWriteUtcTicks == _version.LastWriteUtcTicks
                && string.Equals(observed.SampleFingerprint, _version.SampleFingerprint, StringComparison.Ordinal)
                && !signaled)
                return false;
            _reloading = true;
            while (_readers != 0) Monitor.Wait(_gate);
        }

        PvfArchive? replacement = null;
        try
        {
            _observer?.Opening?.Invoke();
            replacement = new PvfArchive(_settings, _observer?.Chunk);
            replacement.Load(_path, _clientProfilePath);
            PvfArchive? previous;
            lock (_gate)
            {
                if (_closing) throw new ObjectDisposedException(nameof(PvfResourceProvider));
                previous = _archive;
                long generation = checked(_generation + 1);
                var next = PvfResourceVersion.Read(_path, generation);
                var ready = replacement!;
                _archive = replacement;
                _opening = new Lazy<PvfArchive>(() => ready, LazyThreadSafetyMode.ExecutionAndPublication);
                _generation = generation;
                _version = next;
                Volatile.Write(ref _sourceChanged,0);
                _reloading = false;
                replacement = null;
                Monitor.PulseAll(_gate);
            }
            previous?.Dispose();
            return true;
        }
        catch
        {
            replacement?.Dispose();
            lock (_gate)
            {
                _reloading = false;
                Monitor.PulseAll(_gate);
            }
            throw;
        }
    }

    private void ArmSourceWatcher()
    {
        try
        {
            string full=Path.GetFullPath(_path);
            var watcher=new FileSystemWatcher(Path.GetDirectoryName(full)!,Path.GetFileName(full))
            {
                NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.CreationTime,
                IncludeSubdirectories=false,
                EnableRaisingEvents=true
            };
            FileSystemEventHandler changed=(_,_)=>Volatile.Write(ref _sourceChanged,1);
            RenamedEventHandler renamed=(_,_)=>Volatile.Write(ref _sourceChanged,1);
            watcher.Changed+=changed;watcher.Created+=changed;watcher.Deleted+=changed;watcher.Renamed+=renamed;
            lock(_gate)
            {
                if(_closing){watcher.Dispose();return;}
                _watcher?.Dispose();_watcher=watcher;
            }
        }
        catch
        {
            // Size/mtime/sample polling remains the fallback when a watcher
            // cannot be attached to the PVF directory.
        }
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

    private string Text(PvfArchive archive, int index)
    {
        long generation;
        lock (_gate) generation = _generation;
        string result = _texts.Get((generation,index), () =>
        {
            _observer?.Text?.Invoke(index);
            string text = archive.DecodeText(Raw(archive, index), archive.Items[index].DataType);
            SourceCurrent(archive);
            return text;
        });
        SourceCurrent(archive);
        return result;
    }

    public ResourceProbe Probe(string resourcePath)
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
        return Text(read.Archive, Entry(read.Archive, resourcePath, maximumBytes));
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
        long generation; lock (_gate) generation = _generation;
        string text=_commerceTexts.Get((generation,index),()=>
        {
            _observer?.Text?.Invoke(index);
            string result=archive.DecodeTextBounded(Raw(archive,index),archive.Items[index].DataType,2*1024*1024);
            SourceCurrent(archive);return result;
        });
        SourceCurrent(archive);
        return text;
    }
    internal ResourceIndex ReadCommerceIndex(string category)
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
        long generation; lock (_gate) generation = _generation;
        string text=_fateAbilityText.Get((generation,index),()=>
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
        const string cacheCategory="__fate_portal";
        string sourceFingerprint=archive.EntryFingerprint(index);
        var persisted=PersistentPvfIndexCache.TryLoad(_persistentIndexCacheDirectory,cacheCategory,1024*1024,
            path,archive.DirectoryFingerprint,sourceFingerprint);
        if(persisted is not null){SourceCurrent(archive);return persisted;}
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
        var result=new ResourceIndex(path,selected.ToImmutable());
        PersistentPvfIndexCache.TrySave(_persistentIndexCacheDirectory,cacheCategory,1024*1024,result,
            archive.DirectoryFingerprint,sourceFingerprint);
        SourceCurrent(archive);return result;
    }
    internal ResourceIndex ReadIndependentDropIndex()
    {
        const string path="etc/independentdrop.lst";
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,1024*1024);
        const string cacheCategory="__independent_drop";
        string sourceFingerprint=archive.EntryFingerprint(index);
        var persisted=PersistentPvfIndexCache.TryLoad(_persistentIndexCacheDirectory,cacheCategory,1024*1024,
            path,archive.DirectoryFingerprint,sourceFingerprint);
        if(persisted is not null){SourceCurrent(archive);return persisted;}
        IReadOnlyDictionary<long,string> entries;
        if(archive.Items[index].DataType==1)entries=DecodeIndependentDropIndex(Raw(archive,index),archive.ResolveString);
        else
        {
            string text=Text(archive,index);var rows=new Dictionary<long,string>();int consumed=0;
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
        var result=new ResourceIndex(path,entries); // Empty is valid for this version.
        PersistentPvfIndexCache.TrySave(_persistentIndexCacheDirectory,cacheCategory,1024*1024,result,
            archive.DirectoryFingerprint,sourceFingerprint);
        SourceCurrent(archive);return result;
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
        long generation; lock (_gate) generation = _generation;
        ResourceIndex result = _indexes.Get((generation,category.ToLowerInvariant(),maximumBytes), () =>
        {
            using var read = Acquire();
            var archive = read.Archive;
            bool fullPaths=archive.Find($"list/{category}.lst")>=0;
            string sourcePath=fullPaths?$"list/{category}.lst":$"{category}/{category}.lst";
            int index = Entry(archive, sourcePath, maximumBytes);
            string sourceFingerprint = archive.EntryFingerprint(index);
            var persisted = PersistentPvfIndexCache.TryLoad(_persistentIndexCacheDirectory,
                category.ToLowerInvariant(), maximumBytes, sourcePath, archive.DirectoryFingerprint, sourceFingerprint);
            if (persisted is not null)
            {
                SourceCurrent(archive);
                return persisted;
            }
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
                foreach(Match row in Regex.Matches(Text(archive,index),"(-?\\d+)\\s+`([^`]+)`"))
                {
                    long id=long.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
                    if(id<0 && category.Equals("monster",StringComparison.OrdinalIgnoreCase))id=unchecked((uint)id);
                    entries.TryAdd(id,IndexPath(category,fullPaths,row.Groups[2].Value));
                }
            }
            if(entries.Count==0)throw new InvalidDataException("PVF list has no index entries: "+sourcePath);
            SourceCurrent(archive);
            var result = new ResourceIndex(sourcePath,entries.ToFrozenDictionary());
            PersistentPvfIndexCache.TrySave(_persistentIndexCacheDirectory, category.ToLowerInvariant(), maximumBytes,
                result, archive.DirectoryFingerprint, sourceFingerprint);
            return result;
        });
        using (var check=Acquire()) SourceCurrent(check.Archive);
        lock (_gate)
        {
            if (_generation!=generation) return ReadIndexCore(category,maximumBytes);
        }
        return result;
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
            while (_reloading) Monitor.Wait(_gate);
        }
        try
        {
            _texts.Dispose();
            _commerceTexts.Dispose();
            _fateAbilityText.Dispose();
            _indexes.Dispose();
            FileSystemWatcher? watcher;
            lock (_gate) { watcher=_watcher;_watcher=null; }
            watcher?.Dispose();
            PvfArchive? archive;
            lock (_gate) archive = _archive;
            archive?.DrainChunkReads();
            lock (_gate) { while (_readers != 0) Monitor.Wait(_gate); archive = _archive; }
            archive?.Dispose();
        }
        finally { lock (_gate) { _disposed = true; Monitor.PulseAll(_gate); } }
    }
}
