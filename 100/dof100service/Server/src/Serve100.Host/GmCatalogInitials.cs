using System.Text;
namespace Serve100.Host;

internal static class GmCatalogInitials
{
    // GB2312 一级汉字按拼音排列。只建一份只读表，避免每次检索给所有名称转码。
    private static readonly Lazy<char[]> Han=new(Build);
    private static char[] Build()
    {
        var encoding=CodePagesEncodingProvider.Instance.GetEncoding(936)
            ??throw new InvalidOperationException("GBK code page unavailable");
        const string initials="ABCDEFGHJKLMNOPQRSTWXYZ";
        ReadOnlySpan<int> starts=[1601,1637,1833,2078,2274,2302,2433,2594,2787,3106,3212,3472,
            3635,3722,3730,3858,4027,4086,4390,4558,4684,4925,5249];
        var table=new char[char.MaxValue+1];int index=0;
        Span<byte> bytes=stackalloc byte[2];Span<char> text=stackalloc char[2];
        for(int row=16;row<=55;row++)
        for(int col=1;col<=(row==55?89:94);col++)
        {
            if(index+1<starts.Length&&100*row+col>=starts[index+1])index++;
            bytes[0]=(byte)(row+160);bytes[1]=(byte)(col+160);
            if(encoding.GetChars(bytes,text)==1)table[text[0]]=initials[index];
        }
        return table;
    }
    public static bool Matches(string name,string initials)
    {
        if(name.Length<initials.Length)return false;
        Span<char> buffer=name.Length<=256?stackalloc char[name.Length]:new char[name.Length];
        var table=Han.Value;int length=0;
        foreach(char c in name)
        {
            if(char.IsWhiteSpace(c)||char.IsPunctuation(c))continue;
            // 数字、未收录的字等保留分隔，避免把不同词段误拼在一起。
            buffer[length++]=char.IsAsciiLetter(c)?char.ToUpperInvariant(c):table[c];
        }
        return buffer[..length].Contains(initials.AsSpan(),StringComparison.Ordinal);
    }
}
