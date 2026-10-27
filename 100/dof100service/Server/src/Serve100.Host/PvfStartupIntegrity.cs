using System.Security.Cryptography;

namespace Serve100.Host;

public sealed record PvfFileIdentity(long Bytes,string Sha256);
public sealed record PvfStartupIdentity(PvfFileIdentity Server,PvfFileIdentity? Client,bool ExpectedHashChecked);

/// <summary>Readonly startup identity checks, independent of the launcher and player storage.</summary>
public static class PvfStartupIntegrity
{
    /// <summary>
    /// Performs a bounded identity check.  It samples the header and several
    /// evenly distributed blocks, so replacing A with B is noticed without
    /// hashing the complete PVF on every start.  Strict SHA256 remains
    /// available through CheckAsync for pinned or forensic preflight checks.
    /// </summary>
    public static async Task<PvfStartupIdentity> CheckFastAsync(string serverPvf,string? clientDirectory=null,
        string? expectedSha256=null,CancellationToken token=default)
    {
        if (!string.IsNullOrWhiteSpace(expectedSha256))
            return await CheckAsync(serverPvf,clientDirectory,expectedSha256,token);

        using var server=Open(serverPvf);
        var identity=await ReadSampleAsync(server,token);
        PvfFileIdentity? clientIdentity=null;
        if(!string.IsNullOrWhiteSpace(clientDirectory))
        {
            using var client=Open(Path.Combine(clientDirectory,"Script.pvf"));
            clientIdentity=await ReadSampleAsync(client,token);
            if(clientIdentity!=identity)
                throw new InvalidDataException("Client and server Script.pvf sampled identity differs; synchronize the intended PVF and restart both before using resource-dependent items");
        }
        return new(identity,clientIdentity,false);
    }

    public static async Task<PvfStartupIdentity> CheckAsync(string serverPvf,string? clientDirectory=null,
        string? expectedSha256=null,CancellationToken token=default)
    {
        string? expected=string.IsNullOrWhiteSpace(expectedSha256)?null:expectedSha256.Trim();
        if(expected is not null && (expected.Length!=64 || !expected.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Resources:PvfSha256 must be a complete SHA256, or omitted for a custom matching PVF");
        using var server=Open(serverPvf);
        var identity=await ReadAsync(server,token);
        if(expected is not null && !string.Equals(identity.Sha256,expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Server PVF SHA256 differs from Resources:PvfSha256; restore the intended resource or explicitly update the local expected hash");
        PvfFileIdentity? clientIdentity=null;
        if(!string.IsNullOrWhiteSpace(clientDirectory))
        {
            using var client=Open(Path.Combine(clientDirectory,"Script.pvf"));
            clientIdentity=await ReadAsync(client,token);
            if(clientIdentity!=identity)
                throw new InvalidDataException("Client and server Script.pvf size/SHA256 differ; synchronize the intended PVF and restart both before using resource-dependent items");
        }
        return new(identity,clientIdentity,expected is not null);
    }

    private static FileStream Open(string path)=>new(Path.GetFullPath(path),FileMode.Open,FileAccess.Read,FileShare.ReadWrite,
        128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);

    private static async Task<PvfFileIdentity> ReadAsync(FileStream stream,CancellationToken token)
    {
        long bytes=stream.Length;
        if(bytes==0)throw new InvalidDataException("Required Script.pvf is empty");
        string digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
        if(stream.Length!=bytes || stream.Position!=bytes)throw new IOException("PVF changed during startup identity check");
        return new(bytes,digest);
    }

    private static async Task<PvfFileIdentity> ReadSampleAsync(FileStream stream,CancellationToken token)
    {
        long bytes=stream.Length;
        if(bytes==0)throw new InvalidDataException("Required Script.pvf is empty");
        const int block=64*1024;
        long[] offsets=[0,Math.Max(0,bytes/4-block/2),Math.Max(0,bytes/2-block/2),Math.Max(0,bytes*3/4-block/2),Math.Max(0,bytes-block)];
        using var sampled=new MemoryStream(checked(offsets.Length*block+sizeof(long)));
        await sampled.WriteAsync(BitConverter.GetBytes(bytes),token);
        byte[] buffer=new byte[block];
        foreach(long offset in offsets.Distinct())
        {
            stream.Position=offset;
            int want=(int)Math.Min(block,bytes-offset),read=0;
            while(read<want)
            {
                int count=await stream.ReadAsync(buffer.AsMemory(read,want-read),token);
                if(count==0)throw new IOException("PVF changed during startup identity check");
                read+=count;
            }
            await sampled.WriteAsync(buffer.AsMemory(0,want),token);
        }
        if(stream.Length!=bytes)throw new IOException("PVF changed during startup identity check");
        return new(bytes,Convert.ToHexString(SHA256.HashData(sampled.ToArray())));
    }
}
