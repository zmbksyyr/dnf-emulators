using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System;
using System.Linq;
using System.Text;

namespace DNF115CN.Pvf;

/// <summary>
/// Experimental entry appender for small synthetic non-paged archives only.
/// Invariant: no existing hash-index section (HashSize==0), no page protection,
/// no unknown trailing bytes in name block. NOT for a production Script.pvf.
/// </summary>
public static class PvfSyntheticEntryAppender
{
    public static byte[] Append(
        byte[] original, PvfArchiveFormat format, string newPath,
        byte[] data, int dataType = 3)
    {
        return AppendInternal(original,format,newPath,data,dataType,
            allowUnwrappedPagedFixture:false);
    }

    /// <summary>
    /// Only for small, unwrapped synthetic Paged115 archives with zero hash
    /// size. Requires the caller to handle page guards independently.
    /// A real client's nonzero hash region is always rejected.
    /// </summary>
    public static byte[] AppendUnwrappedPagedFixture(
        byte[] unwrappedSynthetic, string newPath,
        byte[] data, int dataType = 3)
    {
        return AppendInternal(unwrappedSynthetic,PvfArchiveFormat.Paged115,
            newPath,data,dataType,allowUnwrappedPagedFixture:true);
    }

    private static byte[] AppendInternal(
        byte[] original, PvfArchiveFormat format, string newPath,
        byte[] data, int dataType, bool allowUnwrappedPagedFixture)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(data);
        if (format == PvfArchiveFormat.Paged115 && !allowUnwrappedPagedFixture)
            throw new NotSupportedException("Paged115 cannot be used with the ordinary fixture entry point.");
        if (format is not (PvfArchiveFormat.LegacyNkpi or PvfArchiveFormat.ProtectedNkpi or PvfArchiveFormat.Paged115))
            throw new ArgumentOutOfRangeException(nameof(format));
        if (original.Length > 32 * 1024 * 1024 || data.Length > 8 * 1024 * 1024)
            throw new ArgumentException("Synthetic fixture size limit exceeded.");
        if (dataType is not (1 or 3))
            throw new ArgumentOutOfRangeException(nameof(dataType),"Only fixture script types 1 and 3 accepted.");
        string path = newPath.Replace('\\','/').Trim('/');
        int slash = path.LastIndexOf('/');
        if (slash <= 0 || slash == path.Length-1 || path.Contains("..",StringComparison.Ordinal)
            || path.Any(c=>c>127 || char.IsControl(c)))
            throw new ArgumentException("Only simple non-traversal ASCII PVF paths are supported.",nameof(newPath));

        var source = (byte[])original.Clone();
        if (!PvfArchive.TryOpen(source,format,out var archive,out string error) || archive == null)
            throw new InvalidDataException("Fixture PVF failed parse: "+error);
        if (archive.FindIndex(path)>=0)
            throw new InvalidOperationException("A PVF entry already exists: "+path);
        var header=archive.Header;
        if (header.HashSize != 0)
            throw new NotSupportedException("Hash index rebuild is unknown: only synthetic HashSize=0 accepted.");
        if (header.FileCount >= 10000 || header.GroupCount >= 1000)
            throw new NotSupportedException("Only small synthetic fixtures supported.");

        var keys=PvfLayout.KeysFor(format);
        int fileEnd=checked(48 + header.FileCount*24);
        int nameStart=checked(fileEnd + header.HashSize);
        int groupStart=checked(nameStart + header.NameSize);
        int bodyStart=checked(groupStart + header.GroupCount*8);
        int bodyEnd=checked(bodyStart + header.BodySize);
        if (bodyEnd != source.Length)
            throw new InvalidDataException("Synthetic fixture has unsupported tail data.");

        // Prove that the name block consists *only* of the known two pools.
        // No unknown metadata may be discarded.
        var nameBlock=source.AsSpan(nameStart,header.NameSize);
        if (nameBlock.Length<24) throw new InvalidDataException("Short name block");
        int cursor=8;
        int compressedAnsi=checked((int)(BinaryPrimitives.ReadUInt32LittleEndian(nameBlock.Slice(cursor,4)) ^ keys.AnsiPoolSizeMask));
        cursor=checked(cursor+8+compressedAnsi);
        if (cursor+8>nameBlock.Length)throw new InvalidDataException("Invalid name-pool boundary");
        int compressedUnicode=checked((int)(BinaryPrimitives.ReadUInt32LittleEndian(nameBlock.Slice(cursor,4)) ^ keys.UnicodePoolSizeMask));
        cursor=checked(cursor+8+compressedUnicode);
        if (cursor!=nameBlock.Length)
            throw new NotSupportedException("Name block contains unknown trailing metadata.");

        byte[] oldAnsi=archive.Strings.CopyAnsiBytes();
        byte[] unicode=archive.Strings.CopyUnicodeBytes();
        string folder=path[..slash];
        string name=path[(slash+1)..];
        using var expandedAnsi=new MemoryStream();
        expandedAnsi.Write(oldAnsi);
        int pathOffset=checked((int)expandedAnsi.Length*2);
        expandedAnsi.Write(Encoding.ASCII.GetBytes(folder));
        expandedAnsi.WriteByte(0);
        int nameOffset=checked((int)expandedAnsi.Length*2);
        expandedAnsi.Write(Encoding.ASCII.GetBytes(name));
        expandedAnsi.WriteByte(0);
        byte[] newAnsi=expandedAnsi.ToArray();

        using var newNameBlock=new MemoryStream();
        newNameBlock.Write(nameBlock.Slice(0,8));
        WritePool(newNameBlock,newAnsi,keys.AnsiPool,keys.AnsiPoolSizeMask,keys);
        WritePool(newNameBlock,unicode,keys.UnicodePool,keys.UnicodePoolSizeMask,keys);
        byte[] names=newNameBlock.ToArray();
        byte[] newChunk=Compress(data);
        PvfCipher.Transform(keys.BodyChunk,newChunk,keys.Scheme,PvfCipher.DataConstant);

        int newFileCount=checked(header.FileCount+1);
        int newGroupCount=checked(header.GroupCount+1);
        int newBodySize=checked(header.BodySize+newChunk.Length);
        int newGroupOffset=checked(48+newFileCount*24+names.Length);
        int newBodyOffset=checked(newGroupOffset+newGroupCount*8);
        var result=new byte[checked(newBodyOffset+newBodySize)];

        // Copy original table as-is, then insert exactly one new entry.
        source.AsSpan(48,header.FileCount*24).CopyTo(result.AsSpan(48));
        var entry=result.AsSpan(48+header.FileCount*24,24);
        BinaryPrimitives.WriteInt32LittleEndian(entry,nameOffset);
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(4),pathOffset);
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(8),header.GroupCount);
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(12),0);
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(16),data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(20),dataType);
        names.CopyTo(result,newGroupOffset-names.Length);

        byte[] oldGroups=source.AsSpan(groupStart,header.GroupCount*8).ToArray();
        PvfCipher.Transform(keys.GroupTable,oldGroups,keys.Scheme,PvfCipher.DataConstant);
        byte[] newGroups=new byte[newGroupCount*8];
        oldGroups.CopyTo(newGroups,0);
        BinaryPrimitives.WriteInt32LittleEndian(newGroups.AsSpan(header.GroupCount*8),newBodySize);
        BinaryPrimitives.WriteInt32LittleEndian(newGroups.AsSpan(header.GroupCount*8+4),data.Length);
        PvfCipher.Transform(keys.GroupTable,newGroups,keys.Scheme,PvfCipher.DataConstant);
        newGroups.CopyTo(result,newGroupOffset);

        source.AsSpan(bodyStart,header.BodySize).CopyTo(result.AsSpan(newBodyOffset));
        newChunk.CopyTo(result,newBodyOffset+header.BodySize);
        byte[] newHeader=source.AsSpan(0,48).ToArray();
        if(format==PvfArchiveFormat.LegacyNkpi) PvfCipher.ApplyGuard(newHeader);
        PvfCipher.Transform(keys.Header,newHeader,keys.Scheme,PvfCipher.DataConstant);
        BinaryPrimitives.WriteInt32LittleEndian(newHeader.AsSpan(24),newFileCount);
        BinaryPrimitives.WriteInt32LittleEndian(newHeader.AsSpan(32),newBodySize);
        BinaryPrimitives.WriteInt32LittleEndian(newHeader.AsSpan(36),newGroupCount);
        BinaryPrimitives.WriteInt32LittleEndian(newHeader.AsSpan(44),names.Length);
        PvfCipher.Transform(keys.Header,newHeader,keys.Scheme,PvfCipher.DataConstant);
        if(format==PvfArchiveFormat.LegacyNkpi) PvfCipher.ApplyGuard(newHeader);
        newHeader.CopyTo(result,0);

        if(!PvfArchive.TryOpen((byte[])result.Clone(),format,out var check,out error) || check==null)
            throw new InvalidDataException("Rebuilt archive failed reopen: "+error);
        if(check.FileCount!=newFileCount || check.ChunkCount!=newGroupCount
           || check.FindIndex(path)<0 || !check.ReadRaw(path).AsSpan().SequenceEqual(data))
            throw new InvalidDataException("New entry failed readback");
        for(int i=0;i<header.FileCount;i++)
        {
            if(check.GetPath(i)!=archive.GetPath(i) ||
               !check.ReadRaw(i).AsSpan().SequenceEqual(archive.ReadRaw(i)))
                throw new InvalidDataException("Existing entry changed: "+i);
        }
        return result;
    }

    private static void WritePool(MemoryStream output,byte[] bytes,string key,uint mask,PvfSectionKeys keys)
    {
        byte[] compressed=Compress(bytes);
        Span<byte> sizes=stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(sizes,(uint)compressed.Length^mask);
        BinaryPrimitives.WriteUInt32LittleEndian(sizes.Slice(4),(uint)bytes.Length^(uint)compressed.Length);
        output.Write(sizes);
        PvfCipher.Transform(key,compressed,keys.Scheme,PvfCipher.StringConstant);
        output.Write(compressed);
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var stream=new MemoryStream();
        using(var zip=new ZLibStream(stream,CompressionLevel.Optimal,true))
            zip.Write(bytes);
        var result = stream.ToArray();
        // The runtime can emit zero bytes for empty input: a PVF group
        // still requires a valid zlib stream and nonzero compressed length.
        return bytes.Length == 0 && result.Length == 0
            ? new byte[] { 0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01 }
            : result;
    }
}
