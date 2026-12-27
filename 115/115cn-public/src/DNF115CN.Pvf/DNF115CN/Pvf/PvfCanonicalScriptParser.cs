using System;
using System.Collections.Generic;
using System.Globalization;

namespace DNF115CN.Pvf;

/// <summary>
/// Parses the canonical text emitted by PvfScriptDecoder, including its
/// explicit {8=...}, {10=...}, {5=...} and {7=...} markers.
/// This is stricter than the general PvfTokens.ParseText text helper.
/// </summary>
public static class PvfCanonicalScriptParser
{
    public static PvfToken[] Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if(text.Length>8*1024*1024)
            throw new NotSupportedException("Canonical text exceeds 8 MiB limit.");
        var result=new List<PvfToken>();
        int i=0;
        while(i<text.Length)
        {
            char current=text[i];
            if(char.IsWhiteSpace(current) || current==',' || current=='\0' || current=='\ufeff')
            {i++;continue;}
            if(current=='/' && i+1<text.Length && text[i+1]=='/')
            {while(i<text.Length && text[i]!='\n')i++;continue;}
            if(current=='{')
            {
                int begin=i++;
                int numberStart=i;
                while(i<text.Length && char.IsAsciiDigit(text[i]))i++;
                if(i==numberStart || i>=text.Length || text[i++]!='=')
                    throw new PvfFormatException("Invalid canonical brace marker at "+begin);
                if(!byte.TryParse(text.AsSpan(numberStart,i-numberStart-1),
                    NumberStyles.None,CultureInfo.InvariantCulture,out byte kind) ||
                    kind is not (5 or 7 or 8 or 10))
                    throw new PvfFormatException("Unsupported canonical brace token.");
                if(i>=text.Length || text[i++]!=(char)96)
                    throw new PvfFormatException("Expected canonical quoted text.");
                int bodyStart=i;
                while(i<text.Length && text[i]!=(char)96)i++;
                if(i>=text.Length)throw new PvfFormatException("Unclosed canonical token.");
                string body=text[bodyStart..i++];
                if(i>=text.Length || text[i++]!='}')
                    throw new PvfFormatException("Expected closing canonical marker.");
                if(kind is 5 or 7)
                {
                    if(body.Length>0)throw new PvfFormatException("Empty marker has nonempty content.");
                    result.Add(new PvfToken(kind,0));
                }
                else result.Add(new PvfToken(kind,0,body));
                continue;
            }
            if(current=='[')
            {
                int start=i++;
                while(i<text.Length && text[i]!=']')i++;
                if(i>=text.Length)throw new PvfFormatException("Unclosed label.");
                i++;
                result.Add(new PvfToken(3,0,text[start..i]));
                continue;
            }
            if(current==(char)96 || current=='"')
            {
                char quote=current;
                int begin=++i;
                while(i<text.Length && text[i]!=quote)i++;
                if(i>=text.Length)throw new PvfFormatException("Unclosed quoted string.");
                result.Add(new PvfToken(6,0,text[begin..i++]));
                continue;
            }
            int wordStart=i;
            while(i<text.Length && !char.IsWhiteSpace(text[i]) &&
                text[i]!=',' && text[i]!='[' && text[i]!='{' &&
                text[i]!=(char)96 && text[i]!='"')i++;
            if(i==wordStart)throw new PvfFormatException("Unexpected token character at "+i);
            string word=text[wordStart..i];
            if(int.TryParse(word,NumberStyles.Integer,CultureInfo.InvariantCulture,out int integer))
                result.Add(new PvfToken(0,integer));
            else if(float.TryParse(word,NumberStyles.Float,CultureInfo.InvariantCulture,out float single))
                result.Add(new PvfToken(2,BitConverter.SingleToInt32Bits(single)));
            else
                result.Add(new PvfToken(6,0,word));
        }
        return result.ToArray();
    }

    /// <summary>
    /// With unchanged string references and exact textual token semantics,
    /// re-encodes an existing script; numbers may be edited without adding
    /// new strings, but the output has not been validated by the game.
    /// </summary>
    public static byte[] ReencodeUsingOriginalStringReferences(
        string canonicalText, ReadOnlySpan<byte> originalRaw, PvfStringPool pool)
    {
        var fresh=Parse(canonicalText);
        byte[] raw=originalRaw.ToArray();
        var old=PvfTokens.Decode(raw,pool);
        if(fresh.Length!=old.Length)
            throw new NotSupportedException("Token count changed; original references cannot safely be reused.");
        for(int i=0;i<fresh.Length;i++)
        {
            if(fresh[i].Kind!=old[i].Kind)
                throw new NotSupportedException("Token type changed at "+i);
            if(fresh[i].Kind is 3 or 6 or 8 or 10 &&
                !string.Equals(fresh[i].Text,old[i].Text,StringComparison.Ordinal))
                throw new NotSupportedException("String changed at "+i+"; new pool reference required.");
            if(fresh[i].Kind is 5 or 7 && fresh[i].Bits!=old[i].Bits)
                throw new NotSupportedException("Empty marker payload changed.");
            // Canonical decoder prints floats with only two decimal places.
            // Never silently round or change a floating-point bit pattern.
            if(fresh[i].Kind is 2 && fresh[i].Bits != old[i].Bits)
                throw new NotSupportedException("Float text differs from exact original bits; lossless re-encoding unavailable.");
        }
        for(int i=0;i<fresh.Length;i++)
        {
            int offset=i*5;
            if(fresh[i].Kind is 0 or 2)
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(
                    raw.AsSpan(offset+1,4),fresh[i].Bits);
        }
        return raw;
    }
}
