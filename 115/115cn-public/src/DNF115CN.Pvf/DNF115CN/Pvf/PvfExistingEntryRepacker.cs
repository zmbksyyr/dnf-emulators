using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace DNF115CN.Pvf;

/// <summary>
/// Repackages existing entries of a non-paged PVF without touching its path,
/// hash or string tables. Rejects Paged115 until page protection can be
/// recreated and independently verified. Never modifies the input buffer.
/// </summary>
public static class PvfExistingEntryRepacker
{
    private const int HeaderBytes = 48;
    private const int FileEntryBytes = 24;

    public static byte[] Repack(
        byte[] original,
        PvfArchiveFormat format,
        IReadOnlyDictionary<string, byte[]> replacements)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(replacements);
        if (format == PvfArchiveFormat.Paged115)
            throw new NotSupportedException("Paged115 page guards and key-table rewrapping are not implemented.");
        if (format != PvfArchiveFormat.ProtectedNkpi && format != PvfArchiveFormat.LegacyNkpi)
            throw new ArgumentOutOfRangeException(nameof(format));
        if (replacements.Count == 0) return (byte[])original.Clone();

        // Always parse from an independent buffer; OpenBytes must never receive
        // the caller's mutable original.
        var input = (byte[])original.Clone();
        if (!PvfArchive.TryOpen(input, format, out var archive, out string reason) || archive == null)
            throw new InvalidDataException("Input PVF failed validation: " + reason);
        var table = new PvfFileItem[archive.FileCount];
        var groups = new Dictionary<int, List<(int Index, PvfFileItem File)>>();
        for (int i = 0; i < table.Length; i++)
        {
            var row = archive.GetItem(i);
            table[i] = row;
            if (!groups.TryGetValue(row.ChunkIndex, out var members))
                groups[row.ChunkIndex] = members = new();
            members.Add((i, row));
        }

        var changed = new Dictionary<int, byte[]>();
        var used = new HashSet<int>();
        foreach (var pair in replacements)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null)
                throw new ArgumentException("A replacement path and byte payload are required.");
            int index = archive.FindIndex(pair.Key);
            if (index < 0) throw new FileNotFoundException("No existing PVF entry: " + pair.Key);
            if (!used.Add(index))
                throw new ArgumentException("Duplicate path aliases in replacement set.");
            changed[index] = pair.Value;
        }

        var chunks = new List<byte[]>(archive.ChunkCount);
        var originalSizes = new List<int>(archive.ChunkCount);
        int totalBody = 0;
        for (int group = 0; group < archive.ChunkCount; group++)
        {
            if (groups.TryGetValue(group, out var members) && members.Any(m => changed.ContainsKey(m.Index)))
            {
                byte[] oldChunk = archive.DecodeChunk(group);
                members.Sort((x,y) => x.File.DataOffset.CompareTo(y.File.DataOffset));
                using var next = new MemoryStream();
                int cursor = 0;
                foreach (var (index, row) in members)
                {
                    if (row.DataOffset < cursor || row.DataSize < 0 ||
                        (long)row.DataOffset + row.DataSize > oldChunk.Length)
                        throw new InvalidDataException("Overlapping or out-of-bounds file: " + index);
                    next.Write(oldChunk, cursor, row.DataOffset - cursor);
                    int newStart = checked((int)next.Length);
                    byte[] payload = changed.TryGetValue(index, out var replacement)
                        ? replacement : oldChunk.AsSpan(row.DataOffset, row.DataSize).ToArray();
                    next.Write(payload);
                    table[index] = row with { DataOffset = newStart, DataSize = payload.Length };
                    cursor = checked(row.DataOffset + row.DataSize);
                }
                next.Write(oldChunk, cursor, oldChunk.Length - cursor);
                byte[] expanded = next.ToArray();
                originalSizes.Add(expanded.Length);
                chunks.Add(CompressAndEncrypt(expanded, format));
            }
            else
            {
                // Unchanged blocks are recompressed for now, because the
                // public archive parser does not expose the encrypted byte
                // ranges; their decompressed content is preserved exactly.
                byte[] expanded = archive.DecodeChunk(group);
                originalSizes.Add(expanded.Length);
                chunks.Add(CompressAndEncrypt(expanded, format));
            }
            totalBody = checked(totalBody + chunks[^1].Length);
        }

        var hdr = archive.Header;
        var keys = PvfLayout.KeysFor(format);
        int tableEnd = checked(HeaderBytes + hdr.FileCount * FileEntryBytes);
        int hashEnd = checked(tableEnd + hdr.HashSize);
        int nameEnd = checked(hashEnd + hdr.NameSize);
        int groupEnd = checked(nameEnd + hdr.GroupCount * 8);
        if (groupEnd > input.Length)
            throw new InvalidDataException("PVF metadata is truncated.");
        int size = checked(groupEnd + totalBody);
        var output = new byte[size];
        // Preserve unknown hash and name metadata byte-for-byte.
        input.AsSpan(HeaderBytes, nameEnd - HeaderBytes).CopyTo(output.AsSpan(HeaderBytes));
        for (int i = 0; i < table.Length; i++)
        {
            int offset = checked(HeaderBytes + i * FileEntryBytes);
            var item = table[i];
            // Only rewrite the fields that can change. Path/name/ID/type remain intact.
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset+8), item.ChunkIndex);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset+12), item.DataOffset);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset+16), item.DataSize);
        }
        byte[] encodedGroups = new byte[checked(hdr.GroupCount * 8)];
        int cumulative = 0;
        for (int group = 0; group < chunks.Count; group++)
        {
            cumulative = checked(cumulative + chunks[group].Length);
            BinaryPrimitives.WriteInt32LittleEndian(encodedGroups.AsSpan(group * 8), cumulative);
            BinaryPrimitives.WriteInt32LittleEndian(encodedGroups.AsSpan(group * 8 + 4),
                originalSizes[group]);
        }
        PvfCipher.Transform(keys.GroupTable,encodedGroups,keys.Scheme,PvfCipher.DataConstant);
        encodedGroups.CopyTo(output, nameEnd);
        int cursorBody=groupEnd;
        foreach(var chunk in chunks)
        {
            chunk.CopyTo(output,cursorBody);
            cursorBody += chunk.Length;
        }
        byte[] header = input.AsSpan(0, HeaderBytes).ToArray();
        if (format == PvfArchiveFormat.LegacyNkpi)
            PvfCipher.ApplyGuard(header);
        PvfCipher.Transform(keys.Header, header, keys.Scheme, PvfCipher.DataConstant);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(PvfHeader.BodySizeOffset),totalBody);
        PvfCipher.Transform(keys.Header,header,keys.Scheme,PvfCipher.DataConstant);
        if (format == PvfArchiveFormat.LegacyNkpi)
            PvfCipher.ApplyGuard(header);
        header.CopyTo(output,0);

        // Round-trip against the existing independent parser. Verify every
        // existing file, not only changed entries; reject incompatible output.
        if (!PvfArchive.TryOpen((byte[])output.Clone(), format, out var result, out var error) ||
            result == null)
            throw new InvalidDataException("Rebuilt PVF failed reopen: " + error);
        if (result.FileCount != archive.FileCount || result.ChunkCount != archive.ChunkCount)
            throw new InvalidDataException("PVF layout changed unexpectedly.");
        for (int i = 0; i < table.Length; i++)
        {
            if (result.GetPath(i) != archive.GetPath(i))
                throw new InvalidDataException("PVF path modified unexpectedly: " + i);
            byte[] expected = changed.TryGetValue(i,out var replacement)
                ? replacement : archive.ReadRaw(i);
            if (!expected.AsSpan().SequenceEqual(result.ReadRaw(i)))
                throw new InvalidDataException("PVF payload changed unexpectedly: " + i);
        }
        return output;
    }

    private static byte[] CompressAndEncrypt(byte[] plain, PvfArchiveFormat format)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms,CompressionLevel.Optimal,leaveOpen:true))
            zlib.Write(plain);
        byte[] compressed=ms.ToArray();
        // Some ZLibStream implementations emit no data for an empty input.
        // An empty chunk still needs a valid zlib wrapper in the group.
        if (plain.Length == 0 && compressed.Length == 0)
            compressed = [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01];
        var keys=PvfLayout.KeysFor(format);
        PvfCipher.Transform(keys.BodyChunk,compressed,keys.Scheme,PvfCipher.DataConstant);
        return compressed;
    }
}
