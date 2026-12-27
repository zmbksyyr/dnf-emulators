using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Pvf;

/// <summary>
/// Phase8 isolated 115 writer: append one *new* Paged115 file-table path,
/// rebuild the canonical hash index, Unicode pool, group and body sections.
/// Input/output are UNWRAPPED bytes; the caller alone supplies original
/// DNF.exe/sk.dat and wraps page guards. Not yet real-game certified.
/// </summary>
public static class Pvf115NewPathWriter
{
    public sealed record Result(byte[] UnwrappedArchive, int NewFileIndex,
        int NewNameOffset, int NewDirectoryOffset, int UniqueStringCount,
        int NewChunkIndex, int OutputBytes);

    public static Result AppendUnwrapped(byte[] source,string newPath,byte[] payload,int dataType=1)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(payload);
        if(payload.Length==0 || payload.Length>1024*1024)
            throw new ArgumentOutOfRangeException(nameof(payload),"Experimental payload must be 1B..1MiB.");
        if(dataType!=1 && dataType!=3)throw new ArgumentOutOfRangeException(nameof(dataType));
        string path=newPath.Replace('\\','/').Trim('/');
        int slash=path.LastIndexOf('/');
        if(slash<1 || slash>=path.Length-1 || path.Contains("..",StringComparison.Ordinal) ||
           path.Any(c=>c>127 || char.IsControl(c)))
            throw new ArgumentException("New path must be safe and ASCII.",nameof(newPath));
        if(!PvfArchive.TryOpen(source,PvfArchiveFormat.Paged115,out var old,out string reason)
           || old==null)throw new InvalidDataException("Unwrapped input cannot be parsed: "+reason);
        if(old.FindIndex(path)>=0)throw new InvalidOperationException("PVF path already exists: "+path);
        var header=old.Header;var keys=PvfLayout.KeysFor(PvfArchiveFormat.Paged115);
        int oldFileBytes=checked(header.FileCount*24);
        int oldHashAt=checked(48+oldFileBytes);
        int oldNameAt=checked(oldHashAt+header.HashSize);
        int oldGroupsAt=checked(oldNameAt+header.NameSize);
        int oldBodyAt=checked(oldGroupsAt+header.GroupCount*8);
        if(checked(oldBodyAt+header.BodySize)!=source.Length)
            throw new InvalidDataException("Unsupported trailing PVF bytes.");

        string folder=path[..slash], name=path[(slash+1)..];
        var known=new HashSet<int>();
        for(int i=0;i<old.FileCount;i++)
        {
            var row=old.GetItem(i);
            if(row.NameOffset!=-1)known.Add(row.NameOffset);
            if(row.PathOffset!=-1)known.Add(row.PathOffset);
        }
        int nameOffset=-1,folderOffset=-1;
        foreach(int encoded in known)
        {
            string value=old.Strings.Resolve(encoded);
            if(string.Equals(value,name,StringComparison.Ordinal))nameOffset=encoded;
            if(string.Equals(value,folder,StringComparison.Ordinal))folderOffset=encoded;
            if(nameOffset>=0 && folderOffset>=0)break;
        }
        byte[] appendedUnicode=Array.Empty<byte>();
        int nextUnicode=old.Strings.UnicodeLength;
        using(var next=new MemoryStream())
        {
            if(folderOffset<0)
            {
                folderOffset=checked(nextUnicode+1);
                byte[] value=Encoding.Unicode.GetBytes(folder+"\0");
                next.Write(value);nextUnicode=checked(nextUnicode+value.Length);
            }
            if(nameOffset<0)
            {
                nameOffset=checked(nextUnicode+1);
                byte[] value=Encoding.Unicode.GetBytes(name+"\0");
                next.Write(value);nextUnicode=checked(nextUnicode+value.Length);
            }
            appendedUnicode=next.ToArray();
        }
        int newFileCount=checked(header.FileCount+1);
        int newGroupCount=checked(header.GroupCount+1);
        if(nameOffset<0 || folderOffset<0)
            throw new InvalidDataException("Negative new PVF string offsets.");
        known.Add(nameOffset);known.Add(folderOffset);
        int newHashSize=checked(8+newFileCount*8+known.Count*4);
        byte[] names=appendedUnicode.Length==0
            ? source.AsSpan(oldNameAt,header.NameSize).ToArray()
            : RebuildNameBlock(source.AsSpan(oldNameAt,header.NameSize),old,appendedUnicode,keys);
        byte[] compressed=Compress(payload);
        PvfCipher.Transform(keys.BodyChunk,compressed,keys.Scheme,PvfCipher.DataConstant);
        int newBodySize=checked(header.BodySize+compressed.Length);
        int newNameAt=checked(48+newFileCount*24+newHashSize);
        int newGroupsAt=checked(newNameAt+names.Length);
        int newBodyAt=checked(newGroupsAt+newGroupCount*8);
        byte[] output=new byte[checked(newBodyAt+newBodySize)];

        source.AsSpan(48,oldFileBytes).CopyTo(output.AsSpan(48));
        int newRecord=48+oldFileBytes;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(newRecord,4),nameOffset);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(newRecord+4,4),folderOffset);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(newRecord+8,4),header.GroupCount);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(newRecord+12,4),0);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(newRecord+16,4),payload.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(newRecord+20,4),dataType);
        names.CopyTo(output,newNameAt);

        byte[] groups=source.AsSpan(oldGroupsAt,header.GroupCount*8).ToArray();
        PvfCipher.Transform(keys.GroupTable,groups,keys.Scheme,PvfCipher.DataConstant);
        byte[] groupBytes=new byte[checked(newGroupCount*8)];
        groups.CopyTo(groupBytes,0);
        BinaryPrimitives.WriteInt32LittleEndian(groupBytes.AsSpan(header.GroupCount*8,4),newBodySize);
        BinaryPrimitives.WriteInt32LittleEndian(groupBytes.AsSpan(header.GroupCount*8+4,4),payload.Length);
        PvfCipher.Transform(keys.GroupTable,groupBytes,keys.Scheme,PvfCipher.DataConstant);
        groupBytes.CopyTo(output,newGroupsAt);
        source.AsSpan(oldBodyAt,header.BodySize).CopyTo(output.AsSpan(newBodyAt));
        compressed.CopyTo(output,newBodyAt+header.BodySize);

        byte[] hdr=source.AsSpan(0,48).ToArray();
        PvfCipher.Transform(keys.Header,hdr,keys.Scheme,PvfCipher.DataConstant);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(24,4),newFileCount);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(32,4),newBodySize);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(36,4),newGroupCount);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(40,4),newHashSize);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(44,4),names.Length);
        PvfCipher.Transform(keys.Header,hdr,keys.Scheme,PvfCipher.DataConstant);
        hdr.CopyTo(output,0);

        if(!PvfArchive.TryOpen(output,PvfArchiveFormat.Paged115,out var temporary,out reason)
            || temporary==null)throw new InvalidDataException("Temporary output cannot be opened: "+reason);
        byte[] rebuiltHash=Pvf115HashIndexBuilder.BuildCanonical(temporary);
        if(rebuiltHash.Length!=newHashSize)
            throw new InvalidDataException($"Hash size {rebuiltHash.Length} does not match anticipated {newHashSize}.");
        rebuiltHash.CopyTo(output,newRecord+24);
        if(!PvfArchive.TryOpen(output,PvfArchiveFormat.Paged115,out var verified,out reason)
            || verified==null)throw new InvalidDataException("Final output cannot be opened: "+reason);
        if(verified.FileCount!=newFileCount ||
           verified.ChunkCount!=newGroupCount ||
           verified.GetPath(header.FileCount)!=path ||
           !verified.ReadRaw(header.FileCount).AsSpan().SequenceEqual(payload))
            throw new InvalidDataException("New file path/payload failed independent readback.");
        return new Result(output,header.FileCount,nameOffset,folderOffset,known.Count,
            header.GroupCount,output.Length);
    }

    private static byte[] RebuildNameBlock(ReadOnlySpan<byte> original,
        PvfArchive archive,ReadOnlySpan<byte> append,PvfSectionKeys keys)
    {
        if(original.Length<24)throw new InvalidDataException("Missing name pools.");
        int at=8;
        int ansiLength=checked((int)(BinaryPrimitives.ReadUInt32LittleEndian(original.Slice(at,4))^keys.AnsiPoolSizeMask));
        at=checked(at+8+ansiLength);
        if(at+8>original.Length)throw new InvalidDataException("Bad ANSI pool boundary.");
        int unicodeHeader=at;
        int zipped=checked((int)(BinaryPrimitives.ReadUInt32LittleEndian(original.Slice(at,4))^keys.UnicodePoolSizeMask));
        at=checked(at+8+zipped);
        if(at!=original.Length)throw new NotSupportedException("Opaque name trailer not supported.");
        byte[] unicode=archive.Strings.CopyUnicodeBytes();
        byte[] full=new byte[checked(unicode.Length+append.Length)];
        unicode.CopyTo(full,0);append.CopyTo(full.AsSpan(unicode.Length));
        byte[] zippedNew=Compress(full);
        byte[] next=new byte[checked(unicodeHeader+8+zippedNew.Length)];
        original.Slice(0,unicodeHeader).CopyTo(next);
        BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(unicodeHeader,4),(uint)zippedNew.Length^keys.UnicodePoolSizeMask);
        BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(unicodeHeader+4,4),(uint)full.Length^(uint)zippedNew.Length);
        PvfCipher.Transform(keys.UnicodePool,zippedNew,keys.Scheme,PvfCipher.StringConstant);
        zippedNew.CopyTo(next,unicodeHeader+8);
        CryptographicOperations.ZeroMemory(unicode);
        return next;
    }

    private static byte[] Compress(byte[] data)
    {
        using var output=new MemoryStream();
        using(var z=new ZLibStream(output,CompressionLevel.Optimal,leaveOpen:true))z.Write(data);
        return output.ToArray();
    }
}
