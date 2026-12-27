using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Pvf;

/// <summary>
/// Phase8 canonical 115 hash-section reconstruction.
/// Writes file-pair offsets in physical file-table order, then all unique
/// referenced string offsets (except 0xffffffff), sorted by ordinal string.
/// The stream encryption is applied last. Tested against authentic Pvfoi
/// first/second insertions; do not use this alone to certify game load.
/// </summary>
public static class Pvf115HashIndexBuilder
{
    public static byte[] BuildCanonical(PvfArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (archive.Format != PvfArchiveFormat.Paged115)
            throw new NotSupportedException("Canonical builder is limited to 115 Paged PVF.");
        int fileCount = archive.FileCount;
        var offsets = new HashSet<int>();
        byte[] filePairs = new byte[checked(fileCount * 8)];
        for (int i=0; i<fileCount; i++)
        {
            var item=archive.GetItem(i);
            BinaryPrimitives.WriteInt32LittleEndian(filePairs.AsSpan(i*8,4),item.NameOffset);
            BinaryPrimitives.WriteInt32LittleEndian(filePairs.AsSpan(i*8+4,4),item.PathOffset);
            if(item.NameOffset!=-1) offsets.Add(item.NameOffset);
            if(item.PathOffset!=-1) offsets.Add(item.PathOffset);
        }
        string[] terms = new string[offsets.Count];
        int[] ids = new int[offsets.Count];
        int k=0;
        foreach(int offset in offsets)
        {
            ids[k]=offset;
            terms[k]=archive.Strings.Resolve(offset);
            k++;
        }
        Array.Sort(terms,ids,StringComparer.Ordinal);
        // Duplicate strings at different offsets would make the canonical
        // ordering ambiguous; reject rather than silently guess.
        for(int i=1;i<terms.Length;i++)
            if(string.Equals(terms[i-1],terms[i],StringComparison.Ordinal))
                throw new InvalidDataException($"Two distinct offsets share string '{terms[i]}'.");
        byte[] result = new byte[checked(4 + filePairs.Length + 4 + ids.Length*4)];
        BinaryPrimitives.WriteInt32LittleEndian(result,fileCount);
        filePairs.CopyTo(result,4);
        int at=4+filePairs.Length;
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at,4),ids.Length);
        at+=4;
        for(int i=0;i<ids.Length;i++)
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at+i*4,4),ids[i]);
        Pvf115HashStreamResearch.TransformInPlace(result);
        return result;
    }
}
