using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace DNF115CN.Pvf;

/// <summary>
/// Experimental Paged115 fixed-size edit. Input MUST be already unwrapped.
/// Replaces one existing file with the exact same byte length, and only if
/// the re-compressed containing chunk fits in its existing encrypted range.
/// This does not edit paths, name pools, file table, hash section or page keys.
/// </summary>
public static class Pvf115FixedSizeEntryPatcher
{
    public static bool TryPatchDecrypted(
        byte[] decryptedSource,
        string existingPath,
        byte[] sameLengthPayload,
        out byte[]? patchedDecrypted,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(decryptedSource);
        ArgumentNullException.ThrowIfNull(sameLengthPayload);
        patchedDecrypted=null;
        reason="";
        if(string.IsNullOrWhiteSpace(existingPath))
            throw new ArgumentException("An exact PVF path is required",nameof(existingPath));
        if(!PvfArchive.TryOpen(decryptedSource,PvfArchiveFormat.Paged115,
            out var pvf,out var error) || pvf == null)
        {
            reason="Input does not parse as decrypted Paged115 PVF: "+error;
            return false;
        }
        int index=pvf.FindIndex(existingPath);
        if(index<0) {reason="Existing PVF path not found";return false;}
        var file=pvf.GetItem(index);
        if(file.DataSize!=sameLengthPayload.Length)
        {
            reason="Replacement must match existing raw payload length.";
            return false;
        }
        var range=pvf.GetStoredChunkRange(file.ChunkIndex);
        byte[] plain=pvf.DecodeChunk(file.ChunkIndex);
        if(file.DataOffset<0 || (long)file.DataOffset+file.DataSize>plain.Length)
            throw new InvalidDataException("Target file lies beyond its chunk.");
        byte[] modified=(byte[])plain.Clone();
        sameLengthPayload.CopyTo(modified,file.DataOffset);
        byte[] compressed=Compress(modified);
        if(compressed.Length>range.Length)
        {
            reason=$"Compressed chunk growth is unsupported: need {compressed.Length}, reserved {range.Length} bytes.";
            return false;
        }
        // Preserve exact total PVF length and all metadata, including any
        // opaque hash bytes. Extra bytes are padding after the zlib stream.
        var padded=new byte[range.Length];
        compressed.CopyTo(padded,0);
        var keys=PvfLayout.KeysFor(PvfArchiveFormat.Paged115);
        PvfCipher.Transform(keys.BodyChunk,padded,keys.Scheme,PvfCipher.DataConstant);
        var output=(byte[])decryptedSource.Clone();
        padded.CopyTo(output,range.Offset);

        if(!output.AsSpan(0,range.Offset).SequenceEqual(decryptedSource.AsSpan(0,range.Offset)) ||
           !output.AsSpan(range.Offset+range.Length).SequenceEqual(
                decryptedSource.AsSpan(range.Offset+range.Length)))
            throw new InvalidDataException("Data outside the target chunk changed unexpectedly.");
        if(!PvfArchive.TryOpen(output,PvfArchiveFormat.Paged115,out var check,out error) ||
            check == null)
        {
            reason="Reopened patched PVF failed: "+error;
            return false;
        }
        if(check.FileCount!=pvf.FileCount || check.ChunkCount!=pvf.ChunkCount ||
           !check.ReadRaw(index).AsSpan().SequenceEqual(sameLengthPayload))
        {
            reason="Patched file did not read back byte-identically.";
            return false;
        }
        for(int i=0;i<pvf.FileCount;i++)
        {
            var sibling=pvf.GetItem(i);
            if(i==index || sibling.ChunkIndex!=file.ChunkIndex)continue;
            if(!check.ReadRaw(i).AsSpan().SequenceEqual(pvf.ReadRaw(i)))
                throw new InvalidDataException("Neighbor entry in same chunk changed: "+i);
        }
        patchedDecrypted=output;
        reason="Fixed-length in-memory Paged115 chunk replacement verified.";
        return true;
    }

    private static byte[] Compress(byte[] plain)
    {
        using var stream=new MemoryStream();
        using(var zlib=new ZLibStream(stream,CompressionLevel.Optimal,true))
            zlib.Write(plain);
        byte[] result=stream.ToArray();
        if(plain.Length==0 && result.Length==0)
            return [0x78,0x9C,0x03,0x00,0x00,0x00,0x00,0x01];
        return result;
    }
}
