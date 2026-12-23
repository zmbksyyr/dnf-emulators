using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

/// <summary>Provider-owned, bounded memoization of pure resource preparation. Never stores player state.</summary>
internal sealed class PvfPreparationCache : IDisposable
{
    private static readonly byte[] Header="S9A1PREP1"u8.ToArray();
    private static readonly JsonSerializerOptions Json=new() { MaxDepth=128 };
    private readonly object _gate=new();
    private readonly string _path,_identity;
    private readonly int _maxEntries;
    private readonly long _maxBytes;
    private readonly Dictionary<string,byte[]> _entries=new(StringComparer.Ordinal);
    private bool _loaded,_dirty,_released,_disposed;
    private long _bytes,_hits,_misses;
    private readonly HashSet<string> _skipped=new(StringComparer.Ordinal);
    internal string Skipped {get{lock(_gate)return string.Join(",",_skipped.Order());}}
    private void Skip(string category,string reason){lock(_gate){if(_skipped.Count<32)_skipped.Add(category+":"+reason);}}
    internal PvfPreparationCache(string directory,string identity,int maxEntries=1048576,long maxBytes=512L*1024*1024)
    {
        if(maxEntries<1||maxBytes<1)throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _path=Path.Combine(directory,"pvf-prepared-v1.bin");_identity=identity;_maxEntries=maxEntries;_maxBytes=maxBytes;
    }
    internal (int Entries,long Bytes,long Hits,long Misses) Info {get{lock(_gate)return(_entries.Count,_bytes,_hits,_misses);}}
    internal T Cached<T>(string category,string key,Func<T> factory) where T:class
    {
        string name=category+"\0"+key;byte[]? payload;
        if(Encoding.UTF8.GetByteCount(name)>1024) return factory();
        bool released;
        lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);released=_released;Load();_entries.TryGetValue(name,out payload);}
        if(released)return factory();
        if(payload is not null)
        {
            try
            {
                T value=JsonSerializer.Deserialize<T>(payload,Json)!;
                lock(_gate)_hits++;
                return value;
            }
            catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException)
            {lock(_gate){if(_entries.Remove(name))_bytes-=Cost(name,payload);_dirty=true;}}
        }
        lock(_gate)_misses++;
        // The factory owns rejection and must finish before anything is published.
        T result=factory();
        try{payload=JsonSerializer.SerializeToUtf8Bytes(result,Json);}
        catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException){Skip(category,error.GetType().Name);return result;}
        long cost=Cost(name,payload);
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            if(_released)return result;
            if(!_entries.ContainsKey(name)&&_entries.Count<_maxEntries&&payload.Length<=128*1024*1024&&cost<=_maxBytes-_bytes)
            {_entries.Add(name,payload);_bytes+=cost;_dirty=true;}
            else if(!_entries.ContainsKey(name))Skip(category,"admission-"+payload.Length);
        }
        return result;
    }
    private static long Cost(string key,byte[] bytes)=>Encoding.UTF8.GetByteCount(key)+bytes.Length+40L;
    internal void WarmUp(){lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);Load();}}
    private void Load()
    {
        if(_loaded)return;_loaded=true;
        try
        {
            using var stream=new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,FileOptions.SequentialScan);
            if(stream.Length>_maxBytes+4096) return;
            using var reader=new BinaryReader(stream,Encoding.UTF8,true);
            if(!reader.ReadBytes(Header.Length).AsSpan().SequenceEqual(Header)||reader.ReadString()!=_identity)return;
            int count=reader.ReadInt32();if(count<0||count>_maxEntries)return;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for(int i=0;i<count;i++)
            {
                int keyLength=reader.ReadInt32();if(keyLength<1||keyLength>1024)throw new InvalidDataException();
                byte[] keyBytes=reader.ReadBytes(keyLength);if(keyBytes.Length!=keyLength)throw new EndOfStreamException();
                string key=Encoding.UTF8.GetString(keyBytes);
                int length=reader.ReadInt32();if(length<0||length>128*1024*1024||length>stream.Length-stream.Position-32)throw new InvalidDataException();
                byte[] checksum=reader.ReadBytes(32),payload=reader.ReadBytes(length);
                // Include the key to detect a record accidentally reassigned to another resource.
                hash.AppendData(keyBytes);hash.AppendData(payload);
                if(payload.Length!=length||!hash.GetHashAndReset().AsSpan().SequenceEqual(checksum))throw new InvalidDataException();
                long cost=Cost(key,payload);if(cost>_maxBytes-_bytes||!_entries.TryAdd(key,payload))throw new InvalidDataException();
                _bytes+=cost;
            }
            if(stream.Position!=stream.Length)throw new InvalidDataException();
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or ArgumentException)
        {_entries.Clear();_bytes=0;}
    }
    // Only successful complete startup invokes Flush. A fixed pending name bounds disk use;
    // FileShare.None prevents another provider from writing/deleting our pending snapshot.
    internal void Flush()
    {
        lock(_gate)
        {
            if(_disposed||_released||!_dirty)return;
            string pending=_path+".pending";bool owned=false;FileStream? guard=null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                guard=new FileStream(_path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                using(var stream=new FileStream(pending,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan))
                {
                    owned=true;using var writer=new BinaryWriter(stream,Encoding.UTF8,true);
                    writer.Write(Header);writer.Write(_identity);writer.Write(_entries.Count);
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    foreach(var row in _entries)
                    {
                        byte[] key=Encoding.UTF8.GetBytes(row.Key);
                        hash.AppendData(key);hash.AppendData(row.Value);
                        writer.Write(key.Length);writer.Write(key);writer.Write(row.Value.Length);writer.Write(hash.GetHashAndReset());writer.Write(row.Value);
                    }
                    writer.Flush();stream.Flush(true);
                }
                File.Move(pending,_path,true);owned=false;_dirty=false;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){ }
            finally{if(owned){try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}}guard?.Dispose();}
        }
    }
    // Entries only speed up startup and are published by its single Flush. Afterwards every catalog owns its
    // parsed rows, so keeping the serialized copies would hold hundreds of megabytes for nothing.
    internal void Release(){lock(_gate){_loaded=_released=true;_dirty=false;_entries.Clear();_entries.TrimExcess();_bytes=0;}}
    public void Dispose(){lock(_gate){_disposed=true;_entries.Clear();_bytes=0;}}
}
