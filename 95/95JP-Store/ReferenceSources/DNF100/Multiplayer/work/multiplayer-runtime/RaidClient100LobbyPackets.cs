using System.Buffers.Binary;
using System.Text;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

// ServerS5A9 RaidPackets supplies the record-before-success and member-list
// lifecycle. Every width below is rechecked against 100 readers 2d37fe0 and
// 2d381a0. 100 uses N577/N578, twelve record flags and a longer member tail;
// the 95 N590/N591 bytes and legacy DLL N591/N592 are incompatible.
internal static class RaidClient100LobbyPackets
{
    internal const ushort EntryCostOpcode=585;
    // N575 (2d3c900) reads a reserved byte followed by a CP936 string.
    internal static byte[] RaidMessage(string message)=>Build(w=>{w.Write((byte)0);WriteText(w,message,255);});

    // ServerS5A9 RaidPackets.EntryCosts uses the same packed rows as the
    // CN100 reader at 2d3bf27..2d3bf90. This snapshot has no asset effects.
    internal static byte[] EntryCosts(IReadOnlyList<(ushort Actor,short Count)> members)
    {
        var body=new byte[4+5*members.Count];
        BinaryPrimitives.WriteInt32LittleEndian(body,members.Count);
        for(int i=0;i<members.Count;i++)
        {
            var row=members[i];var bytes=body.AsSpan(4+5*i,5);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes,row.Actor);
            bytes[2]=row.Count>0?(byte)1:(byte)0;
            BinaryPrimitives.WriteInt16LittleEndian(bytes[3..],row.Count);
        }
        return body;
    }

    internal const ushort List = 577, Modify = 578, WaitingList = 579, WaitingModify = 580;
    internal readonly record struct OzmaEngraving(byte Sanity,byte Hp,byte Damage);
    internal sealed record Member(ushort Actor,string Name,byte Squad=0,byte PreyPosition=0,byte Clears=0,OzmaGauge100 Sanity=default,
        OzmaEngraving Engraving=default,byte Job=0,byte Growth=0,byte Slot=0,bool LeadsSquad=false);
    internal sealed record Record(uint Key,string Title,byte Type,byte State,byte Phase,uint Argument,byte[] Flags,Member Leader);
    private static readonly Encoding Text=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    internal static byte[] Records(IReadOnlyList<Record> records)=>Build(w=>
    {
        if(records.Count>1000||records.Select(r=>r.Key).Distinct().Count()!=records.Count)throw new InvalidDataException("Raid list is oversized or duplicated");
        w.Write(records.Count);
        foreach(var record in records){WriteRecord(w,record);w.Write((byte)0);}
    });
    internal static byte[] Updated(Record record)=>Build(w=>{w.Write(record.Key);w.Write(2u);WriteRecord(w,record);});
    internal static byte[] SearchResults(uint total,uint offset,IReadOnlyList<(Record Raid,int Members)> page)=>Build(w=>
    {
        w.Write(total);w.Write(offset);w.Write(page.Count);
        foreach(var (raid,members) in page)
        {
            WriteRecord(w,raid);
            w.Write(checked((byte)members));
            // CN100 reads a role byte and a display value per member. Zero is
            // the unspecified role; admission and ticket state live separately.
            for(int i=0;i<members;i++){w.Write((byte)0);w.Write(0u);}
        }
    });
    internal static byte[] Removed(uint key)=>Build(w=>{CheckKey(key);w.Write(key);w.Write(1u);});
    internal static byte[] Members(uint key,IReadOnlyList<Member> members)=>Build(w=>
    {
        CheckKey(key);
        w.Write(key);w.Write(3u);WriteMembers(w,members);
    });
    internal static byte[] CreateSuccess(uint key)=>Build(w=>{CheckKey(key);w.Write((byte)1);w.Write(key);});
    internal static byte[] LeaveSuccess(bool kicked=false)=>[1,kicked?(byte)1:(byte)0];
    internal static byte[] Information(byte mode,Record record,IReadOnlyList<Member> members)=>Build(w=>
    {
        if(mode>2)throw new InvalidDataException("Raid information mode differs");
        CheckKey(record.Key);w.Write((byte)1);w.Write(mode);w.Write(record.Key);
        if(mode is 0 or 2)WriteRecord(w,record);
        if(mode is 1 or 2)WriteMembers(w,members);
    });
    internal static byte[] InformationFailure(byte mode,uint key)=>Build(w=>{w.Write((byte)0);w.Write((ushort)21);w.Write(mode);w.Write(key);});
    internal static byte[] Waiting(IReadOnlyList<(ushort Actor,byte Type)> members)=>Build(w=>
    {
        if(members.Count>1000||members.Any(m=>m.Actor==0||m.Type>7)||members.Select(m=>m.Actor).Distinct().Count()!=members.Count)
            throw new InvalidDataException("Waiting roster identity or size differs");
        w.Write((ushort)members.Count);
        // 2d42160 consumes three additional u8 for each 100 waiting row.
        // Their business meaning remains unverified; keep them neutral.
        foreach(var m in members){w.Write(m.Actor);w.Write(m.Type);w.Write(new byte[3]);}
    });
    internal static byte[] WaitingChanged(ushort actor,byte type,bool added)=>Build(w=>
    {
        if(actor==0||type>7)throw new InvalidDataException("Waiting actor or type differs");
        // 2d42380: remove only has op:u8/id:u16; add appends type + 3u8.
        w.Write(added?(byte)0:(byte)1);w.Write(actor);if(added){w.Write(type);w.Write(new byte[3]);}
    });

    private static void WriteMembers(BinaryWriter w,IReadOnlyList<Member> members)
    {
        if(members.Count is <1 or >20||members.Select(m=>m.Actor).Distinct().Count()!=members.Count)throw new InvalidDataException("Raid members are empty, oversized or duplicated");
        w.Write((byte)members.Count);foreach(var member in members)WriteMember(w,member);
    }

    private static void WriteRecord(BinaryWriter w,Record value)
    {
        CheckKey(value.Key);
        if(value.Type>7||value.Flags.Length!=12)throw new InvalidDataException("Raid record type or twelve-byte flags differ");
        w.Write(value.Key);WriteText(w,value.Title,64);w.Write(value.Type);w.Write(value.State);w.Write(value.Phase);w.Write(value.Argument);
        // Object offsets: 138,13a,13b,13c,13d,13e,13f,141,140,145,142,146.
        // 139 is derived from the key's high byte by the client, not a field.
        w.Write(value.Flags);WriteMember(w,value.Leader);
    }
    private static void WriteMember(BinaryWriter w,Member value)
    {
        if(value.Actor==0||value.Squad>4)throw new InvalidDataException("Raid member identity or squad differs");
        w.Write(value.Actor);w.Write((byte)0);WriteText(w,value.Name,30);
        w.Write(value.Job);w.Write(value.Growth);w.Write(value.Squad);w.Write(value.Slot);
        w.Write(0u);w.Write((ushort)0);w.Write(value.Clears); // 38,3c,3d,40.
        w.Write(0u);w.Write((ushort)0);w.Write(value.LeadsSquad?1u:0u);w.Write((byte)0);
        w.Write(0u);                            // Empty auxiliary string (+50).
        w.Write(value.PreyPosition);w.Write((ushort)0);w.Write(0u); // 78,7a,7c.
        w.Write(0u);                            // Per-dungeon retry map count.
        // 100-only tail: two bools precede the u32; 95 has only one here.
        w.Write((byte)0);w.Write((byte)0);w.Write(0u);w.Write((byte)0);
        w.Write((ushort)0);w.Write((byte)0);w.Write(0u);
        // 2d38620 consumes the three individual engraving levels before the sanity counters.
        w.Write(value.Engraving.Sanity);w.Write(value.Engraving.Hp);w.Write(value.Engraving.Damage);
        w.Write(value.Sanity.Current);w.Write(value.Sanity.Maximum);w.Write(value.Sanity.Transformed);
    }
    internal static void WriteText(BinaryWriter w,string value,int maximum)
    {
        var bytes=Text.GetBytes(value);
        if(bytes.Length<1||bytes.Length>maximum||value.Any(char.IsControl))throw new InvalidDataException("Raid text is empty, oversized or contains controls");
        w.Write(bytes.Length);w.Write(bytes);
    }
    private static void CheckKey(uint key){if(key is 0 or uint.MaxValue)throw new InvalidDataException("Raid key is reserved");}
    private static byte[] Build(Action<BinaryWriter> action)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        action(writer);return stream.ToArray();
    }
}
