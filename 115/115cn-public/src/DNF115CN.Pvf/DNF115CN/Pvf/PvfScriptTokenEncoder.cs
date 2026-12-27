using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DNF115CN.Pvf;

/// <summary>
/// Encoder for the 5-byte token-level form already decoded by PvfTokens.
/// Does not claim to compile arbitrary text into a production STK.
/// Existing string references can be reused byte-for-byte; new strings
/// require an externally rebuilt string pool and archive metadata.
/// </summary>
public static class PvfScriptTokenEncoder
{
    private static bool UsesPool(byte kind) => kind is 3 or 6 or 8 or 10;

    public static byte[] Encode(IReadOnlyList<PvfToken> tokens, Func<string, int> resolveOrAdd)
    {
        ArgumentNullException.ThrowIfNull(resolveOrAdd);
        return EncodeCore(tokens, (token, _) => resolveOrAdd(token.Text!));
    }

    private static byte[] EncodeCore(
        IReadOnlyList<PvfToken> tokens, Func<PvfToken, int, int> resolve)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(resolve);
        byte[] result=new byte[checked(tokens.Count*PvfScriptDecoder.TokenSize)];
        for(int i=0;i<tokens.Count;i++)
        {
            var token=tokens[i] ?? throw new ArgumentException("Token is null.");
            byte kind=token.Kind;
            if(kind is not (0 or 2 or 3 or 5 or 6 or 7 or 8 or 10))
                throw new PvfFormatException($"Unknown token kind {kind} at index {i}.");
            int bits=token.Bits;
            if(UsesPool(kind))
            {
                if(token.Text==null) throw new PvfFormatException("Missing pool-backed text at token "+i);
                bits=resolve(token,i);
                if(bits<0) throw new PvfFormatException("Invalid string reference for token "+i);
            }
            int at=i*PvfScriptDecoder.TokenSize;
            result[at]=kind;
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at+1,4),bits);
        }
        return result;
    }

    /// <summary>
    /// Encode a decoded existing script preserving every token's original
    /// reference. Same text can exist at different offsets in a string pool.
    /// </summary>
    public static byte[] RoundTripExisting(ReadOnlySpan<byte> encoded, PvfStringPool strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
        if(encoded.Length%PvfScriptDecoder.TokenSize!=0)
            throw new PvfFormatException("Truncated token data.");
        var tokens=PvfTokens.Decode(encoded,strings);
        var original=encoded.ToArray();
        byte[] roundTrip=EncodeCore(tokens,(token,index)=>
            BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(index*5+1,4)));
        if(!roundTrip.AsSpan().SequenceEqual(encoded))
            throw new PvfFormatException("Existing token encode round-trip differs.");
        return roundTrip;
    }
}

/// <summary>
/// Append-only Unicode string allocation for small synthetic fixtures.
/// Existing offsets stay intact. A new Unicode string's encoded reference
/// is equal to its byte start offset + 1, per PvfStringPool.Resolve.
/// </summary>
public sealed class PvfSyntheticStringAllocator
{
    private readonly byte[] _originalUnicode;
    private readonly Dictionary<string,int> _offsets=new(StringComparer.Ordinal);
    private readonly MemoryStream _append=new();
    public int AppendedBytes => checked((int)_append.Length);
    public PvfSyntheticStringAllocator(PvfStringPool existing, ReadOnlySpan<byte> witnessRaw)
    {
        ArgumentNullException.ThrowIfNull(existing);
        _originalUnicode=existing.CopyUnicodeBytes();
        if(_originalUnicode.Length%2!=0)throw new PvfFormatException("Odd-size Unicode pool");
        if(witnessRaw.Length%5!=0)throw new PvfFormatException("Bad witness token payload");
        for(int i=0;i<witnessRaw.Length;i+=5)
        {
            byte kind=witnessRaw[i];
            if(kind is not (3 or 6 or 8 or 10))continue;
            int at=BinaryPrimitives.ReadInt32LittleEndian(witnessRaw.Slice(i+1,4));
            if(at<0)continue;
            string text=existing.Resolve(at);
            if(!string.IsNullOrEmpty(text))_offsets.TryAdd(text,at);
        }
    }
    public int ResolveOrAppend(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if(_offsets.TryGetValue(text,out int offset))return offset;
        if(text.Contains('\0'))throw new PvfFormatException("Embedded NUL in string");
        byte[] utf16=Encoding.Unicode.GetBytes(text+"\0");
        if((long)_originalUnicode.Length+_append.Length+utf16.Length>8*1024*1024)
            throw new NotSupportedException("Synthetic pool limit exceeded.");
        int result=checked(_originalUnicode.Length+(int)_append.Length+1);
        _append.Write(utf16);
        _offsets[text]=result;
        return result;
    }
    public PvfStringPool Build(PvfStringPool existing)
    {
        byte[] unicode=new byte[checked(_originalUnicode.Length+(int)_append.Length)];
        _originalUnicode.CopyTo(unicode,0);
        _append.GetBuffer().AsSpan(0,(int)_append.Length).CopyTo(unicode.AsSpan(_originalUnicode.Length));
        return new PvfStringPool(existing.CopyAnsiBytes(),unicode);
    }
}
