namespace Serve100.Game;

// A long-lived character keeps thousands of receipts whose text is rarely read again.
// The storage codec may replace the text of an instance with its compressed record;
// Input and Result then expand it on demand. The visible value never changes.
public sealed partial record LocalRewardReceipt
{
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
        Key=other.Key;Revision=other.Revision;Grants=other.Grants;SpecialGrants=other.SpecialGrants;_text=other._text;
    }

    private PlainText Text
    {
        get
        {
            object text=Volatile.Read(ref _text);
            if(text is PlainText plain)return plain;
            var packed=(PackedText)text;
            if(ReferenceEquals(_lastPacked,packed))return _lastPlain!;
            var value=packed.Unpack(packed.Bytes).Text;
            _lastPlain=value;_lastPacked=packed;return value;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? Packed=>_exact&&Volatile.Read(ref _text) is PackedText packed?packed.Bytes:null;

    [System.Text.Json.Serialization.JsonIgnore]
    public long RetainedBytes=>2L*Key.Length+(Volatile.Read(ref _text) switch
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
        if(Volatile.Read(ref _text) is not PackedText packed)return Result.Contains(marker,StringComparison.Ordinal);
        if(Volatile.Read(ref packed.Search) is {} known&&known.Item1==marker)return known.Item2;
        bool found=Result.Contains(marker,StringComparison.Ordinal);
        Volatile.Write(ref packed.Search,Tuple.Create(marker,found));return found;
    }

    public bool SameText(LocalRewardReceipt other)
    {
        object left=Volatile.Read(ref _text),right=Volatile.Read(ref other._text);
        if(ReferenceEquals(left,right)||left is PackedText a&&right is PackedText b&&a.Bytes.AsSpan().SequenceEqual(b.Bytes))return true;
        var first=Text;var second=other.Text;
        return first.Input==second.Input&&first.Result==second.Result;
    }

    public bool Equals(LocalRewardReceipt? other)=>ReferenceEquals(this,other)||other is not null&&Key==other.Key&&Revision==other.Revision
        &&Grants.Equals(other.Grants)&&SpecialGrants.Equals(other.SpecialGrants)&&SameText(other);
    public override int GetHashCode()=>HashCode.Combine(Key,Revision);
}
