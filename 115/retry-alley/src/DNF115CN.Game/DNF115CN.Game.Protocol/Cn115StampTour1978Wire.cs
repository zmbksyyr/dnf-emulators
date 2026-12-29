#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>56.2.17 application fields from 146F9EA10. Progress is a signed i16 on the native receiver.</summary>
public static class Cn115StampTour1978Wire
{
    public const ushort RequestOpCode=1978;
    public const ushort SnapshotOpCode=2226;
    public static byte[] BuildReply(StampTourActionStatus status)
    {
        if(status is StampTourActionStatus.Applied or StampTourActionStatus.Replayed)return new byte[]{1};
        // [SERVER_POLICY] [SERVER_POLICY] Generic u16 refusal and application u32 error, using local code 1. Native error meanings remain unverified.
        return new byte[]{0,1,0,1,0,0,0};
    }
    public static async System.Threading.Tasks.Task SendSnapshotAsync(GameConnectionState connection,
        StampTourDetail detail,Action check,System.Threading.CancellationToken ct)
    {
        check();
        if(connection.Cn115KeyMaterial is not {Length:334})throw new InvalidDataException("Stamp session unavailable");
        byte[] body=BuildSnapshot(detail);
        byte[] payload=Cn115PacketCipher.Transform(connection.Cn115KeyMaterial,SnapshotOpCode,body,true);
        check();await connection.Sink.SendAsync(DNF115CN.Protocol.Game.GamePacketCn115.Seal(0,SnapshotOpCode,payload),
            "CN115 authoritative stamp-tour S2226",ct).ConfigureAwait(false);
    }
    public static byte[] BuildSnapshot(StampTourDetail detail)
    {
        if(detail.View.Stamps<0 || detail.Missions.Count!=15
            || detail.Missions.Select(m=>(m.Group,m.Id)).Distinct().Count()!=detail.Missions.Count
            || detail.Missions.Any(m=>m.Group is <0 or >3 || m.Id is <0 or >255 || m.Count<0)
            || detail.Groups.Any(g=>g is <0 or >3))
            throw new InvalidDataException("Invalid native stamp projection");
        var groups=detail.Missions.GroupBy(m=>m.Group).OrderBy(g=>g.Key).ToArray();
        if(groups.Length!=4 || groups.Where((g,i)=>g.Key!=i || g.Count()!=(i==3?3:4)
            || !g.OrderBy(m=>m.Id).Select(m=>m.Id).SequenceEqual(Enumerable.Range(0,i==3?3:4))).Any())
            throw new InvalidDataException("Stamp snapshot differs from pinned PVF coordinates");
        byte[] body=new byte[10+groups.Length+5*detail.Missions.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(body,checked((uint)detail.View.Stamps));
        uint mask=0;foreach(int group in detail.Groups)mask|=1u<<group;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),mask);
        body[8]=detail.Complete?(byte)1:(byte)0;body[9]=checked((byte)groups.Length);
        int offset=10;
        foreach(var group in groups)
        {
            var rows=group.OrderBy(m=>m.Id).ToArray();body[offset++]=checked((byte)rows.Length);
            foreach(var row in rows)
            {
                body[offset++]=checked((byte)row.Group);body[offset++]=checked((byte)row.Id);
                body[offset++]=row.Claimed?(byte)1:(byte)0;
                // [SERVER_POLICY] Preserve full server counts and cap only the i16 UI projection.
                BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(offset),checked((short)Math.Min(row.Count,short.MaxValue)));offset+=2;
            }
        }
        return body;
    }
}
