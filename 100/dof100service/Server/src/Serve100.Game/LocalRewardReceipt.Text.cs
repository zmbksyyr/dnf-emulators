namespace Serve100.Game;

// A long-lived character keeps thousands of receipts whose text is rarely read again.
// The storage codec may replace the text of an instance with its compressed record;
// Input and Result then expand it on demand. The visible value never changes.
public sealed partial record LocalRewardReceipt
{
    // The receipt index is immutable for this snapshot. Only a consumer of
    // this specific payload opens it. A copied record always owns its values.
    private sealed class StoredPayload(byte[] digest,uint? monster,bool boss,Func<string,byte[],LocalRewardReceipt> read)
    {
        public readonly byte[] Digest=digest;
        public readonly uint? Monster=monster;
        public readonly bool Boss=boss;
        public readonly Func<string,byte[],LocalRewardReceipt> Read=read;
        public LocalRewardReceipt? Value;
    }
    private readonly StoredPayload? _stored;
    public static LocalRewardReceipt Indexed(string key,long revision,byte[] digest,uint? monster,bool boss,
        Func<string,byte[],LocalRewardReceipt> read)=>new(key,revision,new StoredPayload(digest,monster,boss,read));

    private LocalRewardReceipt(string key,long revision,StoredPayload stored):this(key,"","",revision)=>_stored=stored;
    private LocalRewardReceipt Resolved
    {
        get
        {
            if(_stored is not {} source)return this;
            if(Volatile.Read(ref source.Value) is {} loaded)return loaded;
            var value=source.Read(Key,source.Digest);
            if(value.Key!=Key||value.Revision!=Revision)throw new InvalidDataException("Receipt differs from its indexed identity");
            return Interlocked.CompareExchange(ref source.Value,value,null)??value;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasVerifiedPayload=>_stored is not null;
    internal bool SameIndexedValue(LocalRewardReceipt other)=>_stored is {} a&&other._stored is {} b
        &&Revision==other.Revision&&a.Digest.AsSpan().SequenceEqual(b.Digest);
    public bool MayMatchMonster(uint code)=>_stored?.Monster is not {} indexed||indexed==code;

    private sealed record PlainText(string Input,string Result);
    private sealed class PackedText(byte[] bytes,Func<byte[],LocalRewardReceipt> unpack)
    {
        public readonly byte[] Bytes=bytes;
        public readonly Func<byte[],LocalRewardReceipt> Unpack=unpack;
        // The last marker search. Whole-history scans repeat the same marker on every kill.
        public Tuple<string,bool>? Search;
    }

    // Input and Result of one receipt are normally read together.
    [ThreadStatic] private static PackedText? _lastPacked;
    [ThreadStatic] private static PlainText? _lastPlain;

    // Swapped as one reference, so concurrent readers see either complete form.
    private object _text=new PlainText(Input,Result);
    // False for a `with` copy: the compressed record also names the key, revision and grants of its source.
    private bool _exact;

    private LocalRewardReceipt(LocalRewardReceipt other)
    {
        other=other.Resolved;
        Key=other.Key;Revision=other.Revision;Grants=other.Grants;SpecialGrants=other.SpecialGrants;_text=other._text;
    }

    private PlainText Text
    {
        get
        {
            if(_stored is not null)return Resolved.Text;
            object text=Volatile.Read(ref _text);
            if(text is PlainText plain)return plain;
            var packed=(PackedText)text;
            if(ReferenceEquals(_lastPacked,packed))return _lastPlain!;
            var value=packed.Unpack(packed.Bytes).Text;
            _lastPlain=value;_lastPacked=packed;return value;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? Packed=>_stored is not null?Resolved.Packed:_exact&&Volatile.Read(ref _text) is PackedText packed?packed.Bytes:null;

    [System.Text.Json.Serialization.JsonIgnore]
    public long RetainedBytes=>_stored is {} stored?stored.Digest.Length+(stored.Value?.RetainedBytes??2L*Key.Length):2L*Key.Length+(Volatile.Read(ref _text) switch
    {
        PackedText packed=>packed.Bytes.Length,
        PlainText plain=>2L*(plain.Input.Length+plain.Result.Length),
        _=>0
    });

    // The bytes must encode exactly this receipt.
    public void Pack(byte[] bytes,Func<byte[],LocalRewardReceipt> unpack)
    {
        Volatile.Write(ref _text,new PackedText(bytes,unpack));_exact=true;
    }

    public bool ResultContains(string marker)
    {
        if(_stored is not null)return marker=="\"OculusBossPolicy\""?_stored.Boss:Resolved.ResultContains(marker);
        if(Volatile.Read(ref _text) is not PackedText packed)return Result.Contains(marker,StringComparison.Ordinal);
        if(Volatile.Read(ref packed.Search) is {} known&&known.Item1==marker)return known.Item2;
        bool found=Result.Contains(marker,StringComparison.Ordinal);
        Volatile.Write(ref packed.Search,Tuple.Create(marker,found));return found;
    }

    public bool SameText(LocalRewardReceipt other)
    {
        if(ReferenceEquals(this,other))return true;
        if(_stored is not null||other._stored is not null)return Resolved.SameText(other.Resolved);
        object left=Volatile.Read(ref _text),right=Volatile.Read(ref other._text);
        if(ReferenceEquals(left,right)||left is PackedText a&&right is PackedText b&&a.Bytes.AsSpan().SequenceEqual(b.Bytes))return true;
        var first=Text;var second=other.Text;
        return first.Input==second.Input&&first.Result==second.Result;
    }

    public bool Equals(LocalRewardReceipt? other)=>ReferenceEquals(this,other)||other is not null&&Key==other.Key&&Revision==other.Revision
        &&Grants.Equals(other.Grants)&&SpecialGrants.Equals(other.SpecialGrants)&&SameText(other);
    public override int GetHashCode()=>HashCode.Combine(Key,Revision);
}
