using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed class NativeAdventureFriends(NativePostgres database,NativeTownDirectory directory)
{
    internal const ushort Request=1431,Accept=1432,Delete=1433,Decline=1434,Edit=1435;
    private const string Table="dnf100_compat_social.adventure_contacts";
    private readonly ConcurrentDictionary<Guid,(uint Mid,Action Refresh)> observers=[];

    internal sealed record Command(string Name,string Message,string Memo,byte Group,byte Mode);

    internal Task Initialize(CancellationToken token)=>database.Execute($"""
        BEGIN READ WRITE;
        CREATE SCHEMA IF NOT EXISTS dnf100_compat_social;
        CREATE TABLE IF NOT EXISTS {Table}(
            sender bigint NOT NULL,
            recipient bigint NOT NULL,
            accepted boolean NOT NULL DEFAULT false,
            message text NOT NULL DEFAULT '',
            memo text NOT NULL DEFAULT '',
            group_id smallint NOT NULL DEFAULT 0 CHECK(group_id BETWEEN 0 AND 4),
            PRIMARY KEY(sender,recipient), CHECK(sender<>recipient)
        );
        CREATE INDEX IF NOT EXISTS adventure_contact_recipient ON {Table}(recipient);
        COMMIT;
        """,token);

    internal void Register(MirrorPeer peer,uint mid,Action refresh)=>observers[peer.Id]=(mid,refresh);
    internal void Remove(MirrorPeer peer)=>observers.TryRemove(peer.Id,out _);
    internal void Notify(uint mid)
    {
        foreach(var observer in observers.Values.Where(observer=>observer.Mid==mid))
            observer.Refresh();
    }

    internal static bool TryRead(ushort opcode,ReadOnlySpan<byte> body,out Command? request)
    {
        request=null;
        try
        {
            var reader=new Reader(body);
            byte mode=opcode==Decline?reader.Byte():(byte)0;
            string name=reader.String(32,16);
            string message=opcode==Request?reader.String(80,40):"";
            byte group=opcode is Request or Accept?reader.Byte():(byte)0;
            string memo=opcode is Request or Accept or Edit?reader.String(80,40):"";
            if(opcode==Edit)group=reader.Byte();
            if(name.Length==0||group>4||opcode==Decline&&mode is not (4 or 5)||!reader.Padding)return false;
            request=new(name,message,memo,group,mode);
            return true;
        }
        catch(Exception error)when(error is InvalidDataException or System.Text.DecoderFallbackException){return false;}
    }

    private ref struct Reader(ReadOnlySpan<byte> body)
    {
        private ReadOnlySpan<byte> rest=body;
        internal byte Byte()
        {
            if(rest.IsEmpty)throw new InvalidDataException("Missing adventure friend byte");
            byte value=rest[0];rest=rest[1..];return value;
        }
        internal string String(int byteLimit,int characterLimit)
        {
            if(rest.Length<4)throw new InvalidDataException("Missing adventure friend string");
            uint length=BinaryPrimitives.ReadUInt32LittleEndian(rest);
            rest=rest[4..];
            if(length>byteLimit||length>rest.Length)throw new InvalidDataException("Invalid adventure friend string length");
            string value=NativeRoleFriends.GameNames.GetString(rest[..(int)length]);
            rest=rest[(int)length..];
            if(value.Length>characterLimit||value.Any(char.IsControl))throw new InvalidDataException("Invalid adventure friend text");
            return value;
        }
        internal bool Padding=>rest.Length<16&&rest.IndexOfAnyExcept((byte)0)<0;
    }

    internal async Task<uint?> Change(NativeRoleFriends.Owner owner,ushort opcode,Command command,CancellationToken token)
    {
        string message=NativeRoleFriends.SqlText(command.Message),memo=NativeRoleFriends.SqlText(command.Memo);
        string operation=opcode switch
        {
            Request=>$"""
                INSERT INTO {Table}(sender,recipient,message,memo,group_id)
                SELECT s.owner,s.target,{message},{memo},{command.Group} FROM pg_temp.adventure_pair s
                WHERE NOT EXISTS(SELECT FROM {Table} c WHERE c.sender=s.target AND c.recipient=s.owner)
                    AND (SELECT count(*) FROM {Table} c WHERE c.sender=s.owner OR c.recipient=s.owner)<100
                    AND (SELECT count(*) FROM {Table} c WHERE c.sender=s.target OR c.recipient=s.target)<100
                ON CONFLICT(sender,recipient) DO NOTHING;
                """,
            Accept=>$"""
                WITH approved AS (
                    UPDATE {Table} p SET accepted=true FROM pg_temp.adventure_pair s
                    WHERE p.sender=s.target AND p.recipient=s.owner AND NOT p.accepted RETURNING p.sender,p.recipient
                )
                INSERT INTO {Table}(sender,recipient,accepted,memo,group_id)
                SELECT recipient,sender,true,{memo},{command.Group} FROM approved
                ON CONFLICT(sender,recipient) DO NOTHING;
                """,
            Delete=>$"""
                DELETE FROM {Table} p USING pg_temp.adventure_pair s WHERE p.accepted AND
                    ((p.sender=s.owner AND p.recipient=s.target) OR (p.sender=s.target AND p.recipient=s.owner));
                """,
            Decline when command.Mode==5=>$"""
                DELETE FROM {Table} p USING pg_temp.adventure_pair s WHERE NOT p.accepted AND p.sender=s.owner AND p.recipient=s.target;
                """,
            Decline=>$"""
                DELETE FROM {Table} p USING pg_temp.adventure_pair s WHERE NOT p.accepted AND p.sender=s.target AND p.recipient=s.owner;
                """,
            Edit=>$"""
                UPDATE {Table} p SET memo={memo},group_id={command.Group} FROM pg_temp.adventure_pair s
                WHERE p.accepted AND p.sender=s.owner AND p.recipient=s.target;
                """,
            _=>throw new ArgumentOutOfRangeException(nameof(opcode))
        };
        string condition=opcode switch
        {
            Request=>$"EXISTS(SELECT FROM {Table} p WHERE p.sender=s.owner AND p.recipient=s.target AND NOT p.accepted)",
            Accept or Edit=>$"EXISTS(SELECT FROM {Table} p WHERE p.sender=s.owner AND p.recipient=s.target AND p.accepted)",
            Delete=>$"NOT EXISTS(SELECT FROM {Table} p WHERE p.sender=s.owner AND p.recipient=s.target AND p.accepted)",
            Decline when command.Mode==5=>$"NOT EXISTS(SELECT FROM {Table} p WHERE p.sender=s.owner AND p.recipient=s.target AND NOT p.accepted)",
            _=>$"NOT EXISTS(SELECT FROM {Table} p WHERE p.sender=s.target AND p.recipient=s.owner AND NOT p.accepted)"
        };
        string result=await database.Execute($"""
            BEGIN READ WRITE;
            SELECT pg_advisory_xact_lock(419327, 0);
            CREATE TEMP TABLE adventure_pair ON COMMIT DROP AS
            WITH target AS (
                SELECT account_id FROM dfo_activity.dfo_adventure_accounts WHERE group_name={NativeRoleFriends.SqlText(command.Name)} LIMIT 2
            )
            SELECT a.account_id AS owner,b.account_id AS target,b.m_id AS target_mid
            FROM dfo_identity.dfo_accounts a CROSS JOIN target
            JOIN dfo_identity.dfo_accounts b ON b.account_id=target.account_id
            WHERE a.m_id='{owner.Mid}' AND a.account_id<>b.account_id AND (SELECT count(*) FROM target)=1
              AND {NativeRoleFriends.Owns(owner)};
            {operation}
            SELECT target_mid FROM pg_temp.adventure_pair s WHERE {condition};
            COMMIT;
            """,token);
        return uint.TryParse(result.Trim(),out uint mid)&&mid!=0?mid:null;
    }

    internal async Task<(ushort Opcode,byte[] Body)[]> Read(NativeRoleFriends.Owner owner,CancellationToken token)
    {
        string json=await database.Execute($"""
            WITH active_owner AS (
                SELECT account_id FROM dfo_identity.dfo_accounts WHERE m_id='{owner.Mid}' AND {NativeRoleFriends.Owns(owner)}
            )
            SELECT COALESCE(json_agg(json_build_object('friend',p.accepted,'outgoing',p.sender=a.account_id,
                   'name',d.group_name,'mid',other.m_id,'message',p.message,'memo',p.memo,'group',p.group_id)
                   ORDER BY p.sender,p.recipient),'[]'::json)
            FROM active_owner a JOIN {Table} p ON p.sender=a.account_id OR (NOT p.accepted AND p.recipient=a.account_id)
            JOIN dfo_identity.dfo_accounts other ON other.account_id=CASE WHEN p.sender=a.account_id THEN p.recipient ELSE p.sender END
            JOIN dfo_activity.dfo_adventure_accounts d ON d.account_id=other.account_id;
            """,token);
        using var document=JsonDocument.Parse(json);
        var rows=document.RootElement.EnumerateArray().ToArray();
        var links=rows.Where(row=>row.GetProperty("friend").GetBoolean()).Take(100).ToArray();
        var requests=rows.Where(row=>!row.GetProperty("friend").GetBoolean()).Take(100).ToArray();
        return [(1690,new byte[20]),(1364,Build(links,true)),(1365,Build(requests,false))];

        byte[] Build(JsonElement[] entries,bool friends)
        {
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            writer.Write((byte)entries.Length);
            foreach(var row in entries)
            {
                if(friends)
                {
                    _=uint.TryParse(row.GetProperty("mid").GetString(),out uint mid);
                    var live=directory.Find(mid);
                    byte group=live?.Group??owner.Group;
                    writer.Write((ushort)group);writer.Write(group);
                    WriteString(writer,live?.Name??[]);
                    writer.Write(live?.Level??(byte)0);writer.Write(live?.Job??(byte)0);writer.Write(live?.Growth??(byte)0);
                    writer.Write((ushort)(live?.Channel??0));
                    WriteString(writer,row.GetProperty("name").GetString()!);
                    WriteString(writer,row.GetProperty("memo").GetString()!);
                    writer.Write(0u);writer.Write((byte)0);writer.Write(row.GetProperty("group").GetByte());writer.Write((byte)0);
                }
                else
                {
                    writer.Write(row.GetProperty("outgoing").GetBoolean()?(byte)1:(byte)0);
                    WriteString(writer,row.GetProperty("name").GetString()!);
                    WriteString(writer,row.GetProperty("message").GetString()!);
                    writer.Write(0x7ffeae7fu);
                }
            }
            return stream.ToArray();
        }
    }

    internal static byte[] Reply(ushort opcode,Command command)
    {
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        writer.Write((byte)1);
        if(opcode==Decline)writer.Write(command.Mode);
        WriteString(writer,command.Name);
        if(opcode is Request or Accept){writer.Write(command.Group);WriteString(writer,command.Memo);}
        if(opcode==Edit){WriteString(writer,command.Memo);writer.Write(command.Group);}
        return stream.ToArray();
    }

    private static void WriteString(BinaryWriter writer,string value)=>WriteString(writer,NativeRoleFriends.GameNames.GetBytes(value));
    private static void WriteString(BinaryWriter writer,byte[] value){writer.Write(value.Length);writer.Write(value);}
}
