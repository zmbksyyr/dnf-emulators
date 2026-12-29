using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DNF115CN.Pvf;

/// <summary>
/// Produces a *detached* compiled PVF token stream and Unicode string-pool
/// append delta, without changing any PVF or guessing its opaque hash index.
/// Offsets are based on a caller-proven existing Unicode pool length.
/// The output is staging evidence, not a standalone game-installable STK.
/// </summary>
public static class PvfDetachedScriptCompiler
{
    public sealed record Draft(byte[] TokenData, byte[] UnicodeAppendBytes,
        int NewReferenceCount, int AddedStringCount,
        int BaseUnicodePoolBytes, int TotalUnicodePoolBytes);

    public static Draft Compile(
        string scriptText,
        int baseUnicodePoolBytes,
        IReadOnlyDictionary<string,int>? knownOffsets = null)
    {
        ArgumentNullException.ThrowIfNull(scriptText);
        if(baseUnicodePoolBytes<0 || (baseUnicodePoolBytes&1)!=0)
            throw new ArgumentException("Existing Unicode pool must have an even, nonnegative byte length.");
        if(scriptText.Length>512*1024)
            throw new NotSupportedException("Draft input exceeds 512 KiB.");
        var tokens=PvfTokens.ParseText(scriptText);
        if(tokens.Length>100000)
            throw new NotSupportedException("Too many script tokens.");
        var mapped=new Dictionary<string,int>(StringComparer.Ordinal);
        if(knownOffsets!=null)
        {
            foreach(var pair in knownOffsets)
            {
                if(pair.Key.IndexOf('\0')>=0 || pair.Value<0)
                    throw new ArgumentException("Invalid original pool reference.");
                mapped.Add(pair.Key,pair.Value);
            }
        }
        using var appended=new MemoryStream();
        int added=0;
        int references=0;
        int Resolve(string text)
        {
            references++;
            if(mapped.TryGetValue(text,out int old))return old;
            if(text.IndexOf('\0')>=0)throw new PvfFormatException("Embedded NUL in script text.");
            byte[] encoded=Encoding.Unicode.GetBytes(text+"\0");
            if((long)baseUnicodePoolBytes+appended.Length+encoded.Length>int.MaxValue-1L)
                throw new NotSupportedException("Unicode pool reference exceeds supported range.");
            if(appended.Length+encoded.Length>4*1024*1024)
                throw new NotSupportedException("Draft string pool delta exceeds 4 MiB.");
            int at=checked(baseUnicodePoolBytes+(int)appended.Length+1);
            mapped.Add(text,at);
            appended.Write(encoded);
            added++;
            return at;
        }
        byte[] compiled=PvfScriptTokenEncoder.Encode(tokens,Resolve);
        byte[] unicode=appended.ToArray();
        return new Draft(compiled,unicode,references,added,
            baseUnicodePoolBytes,checked(baseUnicodePoolBytes+unicode.Length));
    }

    /// <summary>
    /// Binds the subset of original references present in a witness token
    /// stream. Duplicate strings choose the first existing offset.
    /// Never scans or rebuilds the entire enormous production string pool.
    /// </summary>
    public static IReadOnlyDictionary<string,int> KnownReferences(
        ReadOnlySpan<byte> raw, PvfStringPool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        if(raw.Length%PvfScriptDecoder.TokenSize!=0)
            throw new PvfFormatException("Truncated original witness tokens.");
        var result=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=0;i<raw.Length;i+=5)
        {
            byte kind=raw[i];
            if(kind is not (3 or 6 or 8 or 10))continue;
            int offset=BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(i+1,4));
            if(offset<0)throw new PvfFormatException("Negative witness string offset.");
            string text=pool.Resolve(offset);
            if(!string.IsNullOrEmpty(text))result.TryAdd(text,offset);
        }
        return result;
    }
}
