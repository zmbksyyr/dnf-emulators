using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace DNF115CN.Pvf;

/// <summary>
/// Strict existing-path Paged115 rewriter operating on UNWRAPPED archive bytes.
/// It does not create a new file-table record, recalculate an unknown hash
/// index or generate page keys. The caller must wrap output page guards using
/// the original page keys when the final page count is unchanged.
/// </summary>
public static class Pvf115ExistingPathBatchWriter
{
    public sealed record Result(
        byte[] UnwrappedArchive,
        int ExistingFilesChanged,
        int ChunksChanged,
        int AddedUnicodeBytes,
        int OriginalBytes,
        int OutputBytes,
        bool OpaqueHashPreserved);

    public static Result RepackUnwrapped(
        byte[] source, IReadOnlyDictionary<string,byte[]> replacements,
        ReadOnlySpan<byte> extraUnicode = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(replacements);
        if(replacements.Count==0 && extraUnicode.IsEmpty)
            throw new ArgumentException("At least one existing-path replacement or Unicode append is required.");
        if(replacements.Count>4096 || extraUnicode.Length>4*1024*1024 || (extraUnicode.Length&1)!=0)
            throw new NotSupportedException("Batch limits: 4096 paths and 4 MiB of UTF-16LE Unicode extension.");
        if(!PvfArchive.TryOpen(source,PvfArchiveFormat.Paged115,out var archive,out string error)
           || archive==null)
            throw new InvalidDataException("Unwrapped source Paged115 invalid: "+error);
        var hdr=archive.Header;
        var keys=PvfLayout.KeysFor(PvfArchiveFormat.Paged115);
        int fileBytes=checked(hdr.FileCount*24);
        int hashStart=checked(48+fileBytes);
        int nameStart=checked(hashStart+hdr.HashSize);
        int groupStart=checked(nameStart+hdr.NameSize);
        int bodyStart=checked(groupStart+hdr.GroupCount*8);
        if((long)bodyStart+hdr.BodySize!=source.Length)
            throw new InvalidDataException("Unexpected Paged115 payload trailer.");
        if(hdr.HashSize==0)
            throw new NotSupportedException("This writer requires the original Paged115 hash section.");
        var changes=new Dictionary<int,byte[]>();
        var changedGroups=new Dictionary<int,List<int>>();
        foreach(var (path,data) in replacements)
        {
            if(string.IsNullOrWhiteSpace(path) || data==null)
                throw new ArgumentException("Replacement needs valid path and payload.");
            int index=archive.FindIndex(path);
            if(index<0)
                throw new FileNotFoundException("Cannot add a missing Paged115 path: "+path);
            if(!changes.TryAdd(index,data))
                throw new ArgumentException("Duplicate PVF path aliases.");
            int chunk=archive.GetItem(index).ChunkIndex;
            if(!changedGroups.TryGetValue(chunk,out var list))
                changedGroups[chunk]=list=new();
            list.Add(index);
        }
        // Rebuild the name block only if new Unicode strings exist.
        byte[] newNames=extraUnicode.IsEmpty
            ? source.AsSpan(nameStart,hdr.NameSize).ToArray()
            : RewriteUnicodeNameBlock(source.AsSpan(nameStart,hdr.NameSize),archive,
                extraUnicode,keys);

        // Pre-index all members of touched chunks in a single O(FileCount) pass.
        var chunkMembers=new Dictionary<int,List<(int Index,PvfFileItem Item)>>(changedGroups.Count);
        foreach(int g in changedGroups.Keys) chunkMembers[g]=new List<(int,PvfFileItem)>();
        for(int i=0;i<archive.FileCount;i++)
        {
            var row=archive.GetItem(i);
            if(chunkMembers.TryGetValue(row.ChunkIndex,out var members))
                members.Add((i,row));
        }
        foreach(var members in chunkMembers.Values)
            members.Sort((a,b)=>a.Item.DataOffset.CompareTo(b.Item.DataOffset));

        // Preserve existing hash and file-table sections exactly except the
        // offset/size fields of explicitly touched existing file records.
        using var body=new MemoryStream();
        int[] compressedEnds=new int[archive.ChunkCount];
        int[] originalSizes=new int[archive.ChunkCount];
        var updates=new Dictionary<int,(int Offset,int Length)>();
        for(int g=0;g<archive.ChunkCount;g++)
        {
            var oldRange=archive.GetStoredChunkRange(g);
            if(!changedGroups.TryGetValue(g,out var affected))
            {
                body.Write(source,oldRange.Offset,oldRange.Length);
                originalSizes[g]=oldRange.OriginalSize;
            }
            else
            {
                byte[] expanded=archive.DecodeChunk(g);
                var allMembers=chunkMembers[g];
                using var rebuilt=new MemoryStream();
                int cursor=0;
                foreach(var (index,row) in allMembers)
                {
                    if(row.DataOffset<cursor || row.DataSize<0 ||
                       (long)row.DataOffset+row.DataSize>expanded.Length)
                        throw new InvalidDataException("Overlapping files in changed chunk: "+g);
                    rebuilt.Write(expanded,cursor,row.DataOffset-cursor);
                    int location=checked((int)rebuilt.Length);
                    byte[] payload=changes.TryGetValue(index,out var replacement)
                        ? replacement : expanded.AsSpan(row.DataOffset,row.DataSize).ToArray();
                    rebuilt.Write(payload);
                    if(location!=row.DataOffset || payload.Length!=row.DataSize)
                        updates[index]=(location,payload.Length);
                    cursor=checked(row.DataOffset+row.DataSize);
                }
                rebuilt.Write(expanded,cursor,expanded.Length-cursor);
                byte[] plain=rebuilt.ToArray();
                originalSizes[g]=plain.Length;
                byte[] encoded=Zlib(plain);
                PvfCipher.Transform(keys.BodyChunk,encoded,keys.Scheme,PvfCipher.DataConstant);
                body.Write(encoded);
            }
            compressedEnds[g]=checked((int)body.Length);
        }
        int newBodySize=checked((int)body.Length);
        int newNamesLength=newNames.Length;
        int newGroupStart=checked(nameStart+newNamesLength);
        int newBodyStart=checked(newGroupStart+hdr.GroupCount*8);
        byte[] output=new byte[checked(newBodyStart+newBodySize)];
        // File Table + unknown Hash region copied bit-for-bit first.
        source.AsSpan(48,fileBytes+hdr.HashSize).CopyTo(output.AsSpan(48));
        foreach(var (index,newLocation) in updates)
        {
            int record=checked(48+index*24);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(record+12,4),newLocation.Offset);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(record+16,4),newLocation.Length);
        }
        newNames.CopyTo(output,nameStart);
        byte[] groups=new byte[checked(hdr.GroupCount*8)];
        for(int g=0;g<hdr.GroupCount;g++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(groups.AsSpan(g*8,4),compressedEnds[g]);
            BinaryPrimitives.WriteInt32LittleEndian(groups.AsSpan(g*8+4,4),originalSizes[g]);
        }
        PvfCipher.Transform(keys.GroupTable,groups,keys.Scheme,PvfCipher.DataConstant);
        groups.CopyTo(output,newGroupStart);
        body.GetBuffer().AsSpan(0,newBodySize).CopyTo(output.AsSpan(newBodyStart));
        byte[] header=source.AsSpan(0,48).ToArray();
        PvfCipher.Transform(keys.Header,header,keys.Scheme,PvfCipher.DataConstant);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32,4),newBodySize);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44,4),newNamesLength);
        PvfCipher.Transform(keys.Header,header,keys.Scheme,PvfCipher.DataConstant);
        header.CopyTo(output,0);
        // Verify the true opaque hash bytes are still literally unchanged.
        if(!source.AsSpan(hashStart,hdr.HashSize)
            .SequenceEqual(output.AsSpan(hashStart,hdr.HashSize)))
            throw new InvalidDataException("Unknown Paged115 hash region was modified.");
        if(!PvfArchive.TryOpen(output,PvfArchiveFormat.Paged115,out var verify,out error)
            || verify==null)
            throw new InvalidDataException("Repacked archive failed readback: "+error);
        if(verify.FileCount!=archive.FileCount ||
           verify.ChunkCount!=archive.ChunkCount ||
           verify.Header.HashSize!=hdr.HashSize)
            throw new InvalidDataException("Archive file/hash/group counts changed.");
        foreach(var (index,expected) in changes)
            if(!verify.ReadRaw(index).AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("Changed PVF entry failed readback: "+index);
        foreach(var (group,members) in chunkMembers)
        {
            byte[] oldChunk=archive.DecodeChunk(group);
            byte[] newChunk=verify.DecodeChunk(group);
            foreach(var (i,oldRow) in members)
            {
                if(changes.ContainsKey(i))continue;
                var newRow=verify.GetItem(i);
                if(oldRow.DataSize!=newRow.DataSize ||
                   !oldChunk.AsSpan(oldRow.DataOffset,oldRow.DataSize)
                       .SequenceEqual(newChunk.AsSpan(newRow.DataOffset,newRow.DataSize)))
                    throw new InvalidDataException("Untouched neighbor changed at "+i);
            }
        }
        return new Result(output,changes.Count,changedGroups.Count,extraUnicode.Length,
            source.Length,output.Length,true);
    }

    private static byte[] RewriteUnicodeNameBlock(
        ReadOnlySpan<byte> raw,PvfArchive original,ReadOnlySpan<byte> appended,
        PvfSectionKeys keys)
    {
        if(raw.Length<24)throw new InvalidDataException("Name block too short.");
        int pos=8;
        int ansiSize=checked((int)(BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(pos,4))^keys.AnsiPoolSizeMask));
        pos=checked(pos+8+ansiSize);
        if(ansiSize<=0 || pos+8>raw.Length)
            throw new InvalidDataException("Bad original ANSI segment.");
        int unicodeStart=pos;
        int unicodeSize=checked((int)(BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(pos,4))^keys.UnicodePoolSizeMask));
        pos=checked(pos+8+unicodeSize);
        if(unicodeSize<=0 || pos!=raw.Length)
            throw new NotSupportedException("Opaque extra name metadata cannot be preserved by this writer.");
        byte[] originalUnicode=original.Strings.CopyUnicodeBytes();
        byte[] next=new byte[checked(originalUnicode.Length+appended.Length)];
        originalUnicode.CopyTo(next,0);
        appended.CopyTo(next.AsSpan(originalUnicode.Length));
        byte[] zip=Zlib(next);
        byte[] newName=new byte[checked(unicodeStart+8+zip.Length)];
        raw.Slice(0,unicodeStart).CopyTo(newName);
        BinaryPrimitives.WriteUInt32LittleEndian(newName.AsSpan(unicodeStart,4),
            (uint)zip.Length^keys.UnicodePoolSizeMask);
        BinaryPrimitives.WriteUInt32LittleEndian(newName.AsSpan(unicodeStart+4,4),
            (uint)next.Length^(uint)zip.Length);
        PvfCipher.Transform(keys.UnicodePool,zip,keys.Scheme,PvfCipher.StringConstant);
        zip.CopyTo(newName,unicodeStart+8);
        CryptographicOperations.ZeroMemory(originalUnicode);
        return newName;
    }
    private static byte[] Zlib(byte[] plain)
    {
        using var ms=new MemoryStream();
        using(var compressed=new ZLibStream(ms,CompressionLevel.Optimal,leaveOpen:true))
            compressed.Write(plain);
        byte[] result=ms.ToArray();
        if(result.Length==0&&plain.Length==0)
            return [0x78,0x9C,0x03,0x00,0x00,0x00,0x00,0x01];
        return result;
    }
}
