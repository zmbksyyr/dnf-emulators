using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed partial class NativeGuildDirectory(NativePostgres database,NativeTownDirectory town)
{
    internal const ushort Search=1445,Members=140,MoreMembers=141,Refresh=339,Information=70;
    private const int PageSize=10,MemberPageSize=64;
    internal sealed record SearchFilter(byte Mode,string Name,uint Tags,byte Page);
    internal sealed record Guild(uint Id,byte[] Name,ushort Founder,byte[] FounderName,byte[] Notice,byte[] Introduction,
        byte JoinMode,uint Tags,uint Mark,uint Created,ulong Experience,uint Funds,ushort MemberCount);
    internal sealed record Member(ushort Actor,long Account,byte[] Name,byte[] Memo,ushort Level,byte Job,byte Growth,
        byte Rank,byte Channel,uint Contribution,uint Lifetime);
    internal sealed record Panel(Guild Guild,Member[] Members,byte Rank,(uint Rights,byte[] Name)[] Roles);

    internal static SearchFilter? ReadSearch(ReadOnlySpan<byte> body)
    {
        if(body.Length<5)return null;
        byte mode=body[0];
        if(mode==2&&body.Length>=6&&Padding(body,6))
            return new(mode,"",BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),body[5]);
        int size=BinaryPrimitives.ReadInt32LittleEndian(body[1..]);
        if(mode>1||size is <1 or >49||!Padding(body,5+size)||body.Slice(5,size).Contains((byte)0))return null;
        try
        {
            string name=NativeRoleFriends.GameNames.GetString(body.Slice(5,size)).Trim();
            return name.Length==0||name.Any(char.IsControl)?null:new(mode,name,0,0);
        }
        catch(DecoderFallbackException){return null;}
    }

    internal static bool Padding(ReadOnlySpan<byte> body,int size)=>body.Length>=size&&body.Length-size<16&&
        body[size..].IndexOfAnyExcept((byte)0)<0;

    private const string Fields="""
        SELECT g.guild_id AS id,g.name::text AS name,g.founder_character_id AS founder,
          d.name::text AS founder_name,s.notice::text AS notice,s.introduction::text AS introduction,
          COALESCE(s.join_mode,0) AS join_mode,s.tags::text AS tags,COALESCE(a.mark,0) AS mark,
          g.created_at_ms/1000 AS created,COALESCE(p.experience,0) AS experience,COALESCE(p.funds,0) AS funds,
          (SELECT count(*) FROM dfo_social.guild_members m
           JOIN dfo_identity.dfo_characters c USING(character_id) WHERE m.guild_id=g.guild_id AND c.delete_flag=0) AS members
        FROM dfo_social.dfo_guilds g
        JOIN dfo_identity.dfo_characters d ON d.character_id=g.founder_character_id
        LEFT JOIN dfo_social.guild_settings s USING(guild_id)
        LEFT JOIN dfo_social.guild_appearance a USING(guild_id)
        LEFT JOIN dfo_social.dfo_guild_progress p USING(guild_id)
        """;

    internal async Task<byte[]> SearchPage(NativeRoleFriends.Owner owner,SearchFilter filter,CancellationToken token)
    {
        string name=NativeRoleFriends.SqlText(filter.Name);
        string where=filter.Mode switch
        {
            0=>$"(g.name=convert_to({name},'GBK') OR g.name=convert_to({name},'UTF8'))",
            1=>$"(d.name=convert_to({name},'GBK') OR d.name_bytes=convert_to({name},'GBK') OR d.name=convert_to({name},'UTF8'))",
            _=>filter.Tags==0?"true":$"(s.tags::text ~ '^[0-9]{{1,10}}$' AND (CASE WHEN s.tags::text ~ '^[0-9]{{1,10}}$' THEN s.tags::text::bigint ELSE 0 END & {filter.Tags}::bigint)<>0)"
        };
        string text=await database.Execute($"""
            WITH matched AS ({Fields} WHERE g.active AND {NativeRoleFriends.Owns(owner)} AND {where}),
            page AS (SELECT * FROM matched ORDER BY id LIMIT {PageSize} OFFSET {PageSize*filter.Page})
            SELECT json_build_object('total',(SELECT count(*) FROM matched),
              'rows',COALESCE((SELECT json_agg(page) FROM page),'[]'::json));
            """,token);
        using var decoded=JsonDocument.Parse(text);
        var root=decoded.RootElement;
        var rows=root.GetProperty("rows").EnumerateArray().Select(ReadGuild).ToArray();
        return WriteSearch(root.GetProperty("total").GetUInt32(),filter.Page,rows);
    }

    internal async Task<Panel?> ReadPanel(NativeRoleFriends.Owner owner,CancellationToken token)
    {
        string text=await database.Execute($"""
            WITH current_guild AS ({Fields} JOIN dfo_social.guild_members own ON own.guild_id=g.guild_id
               WHERE g.active AND own.character_id={owner.Actor} AND {NativeRoleFriends.Owns(owner)}),
            roster AS (
               SELECT m.character_id AS actor,m.account_id AS account,a.m_id AS mid,d.name::text AS name,
                 z.memo::text AS memo,d.level,d.job,d.grow_type AS growth,m.rank,
                 COALESCE(p.contribution,0) AS contribution,COALESCE(p.lifetime_contribution,0) AS lifetime
               FROM current_guild g JOIN dfo_social.guild_members m ON m.guild_id=g.id
               JOIN dfo_identity.dfo_characters d ON d.character_id=m.character_id AND d.account_id=m.account_id
               JOIN dfo_identity.dfo_accounts a ON a.account_id=m.account_id
               LEFT JOIN dfo_social.guild_member_states z ON z.character_id=m.character_id AND z.account_id=m.account_id
               LEFT JOIN dfo_social.guild_member_progress p ON p.guild_id=m.guild_id AND p.character_id=m.character_id AND p.active
               WHERE d.delete_flag=0 ORDER BY m.rank,m.character_id LIMIT 512),
            roles AS (SELECT r.rank,r.rights,r.name::text AS name FROM current_guild g
               JOIN dfo_social.guild_roles r ON r.guild_id=g.id WHERE r.rank BETWEEN 0 AND 5)
            SELECT json_build_object('guild',(SELECT row_to_json(g) FROM current_guild g),
              'roster',COALESCE((SELECT json_agg(roster) FROM roster),'[]'::json),
              'roles',COALESCE((SELECT json_agg(roles) FROM roles),'[]'::json));
            """,token);
        using var decoded=JsonDocument.Parse(text);
        var root=decoded.RootElement;
        if(root.GetProperty("guild").ValueKind!=JsonValueKind.Object)return null;
        Guild guild=ReadGuild(root.GetProperty("guild"));
        var members=root.GetProperty("roster").EnumerateArray().Select(row=>
        {
            ushort actor=row.GetProperty("actor").GetUInt16();
            byte channel=uint.TryParse(row.GetProperty("mid").GetString(),out uint mid)&&town.Find(mid) is {} online&&online.Actor==actor?
                online.Channel:byte.MaxValue;
            byte rank=actor==guild.Founder?(byte)1:(byte)Math.Clamp(row.GetProperty("rank").GetInt32(),2,5);
            return new Member(actor,row.GetProperty("account").GetInt64(),Name(row,"name",30),Name(row,"memo",20),
                row.GetProperty("level").GetUInt16(),row.GetProperty("job").GetByte(),row.GetProperty("growth").GetByte(),rank,channel,
                ToUInt(row,"contribution"),ToUInt(row,"lifetime"));
        }).ToArray();
        var own=members.FirstOrDefault(member=>member.Actor==owner.Actor);
        if(own is null)return null;
        var roles=new (uint Rights,byte[] Name)[6];
        string[] defaults=["","会长","副会长","优秀会员","普通会员","会员"];
        for(int i=0;i<roles.Length;i++)roles[i]=(0,NativeRoleFriends.GameNames.GetBytes(defaults[i]));
        foreach(var row in root.GetProperty("roles").EnumerateArray())
        {
            int rank=row.GetProperty("rank").GetInt32();
            var label=Name(row,"name",23);
            roles[rank]=(ToUInt(row,"rights"),label.Length==0?roles[rank].Name:label);
        }
        return new(guild,members,own.Rank,roles);
    }

    private static Guild ReadGuild(JsonElement row)=>new(ToUInt(row,"id"),Name(row,"name",49),row.GetProperty("founder").GetUInt16(),
        Name(row,"founder_name",30),Name(row,"notice",255),Name(row,"introduction",255),row.GetProperty("join_mode").GetByte(),
        uint.TryParse(row.GetProperty("tags").GetString(),out uint tags)?tags:0,ToUInt(row,"mark"),ToUInt(row,"created"),
        checked((ulong)Math.Max(0,row.GetProperty("experience").GetInt64())),ToUInt(row,"funds"),
        (ushort)Math.Clamp(row.GetProperty("members").GetInt32(),0,ushort.MaxValue));

    private static uint ToUInt(JsonElement row,string key)=>(uint)Math.Clamp(row.GetProperty(key).GetInt64(),0,(long)uint.MaxValue);

    private static byte[] Name(JsonElement row,string key,int limit)
    {
        string? text=row.GetProperty(key).GetString();
        if(string.IsNullOrEmpty(text))return [];
        try
        {
            if(text.StartsWith("\\x",StringComparison.Ordinal))
            {
                byte[] raw=Convert.FromHexString(text.AsSpan(2));
                text=NativeRoleFriends.GameNames.GetString(raw);
            }
            text=text.TrimEnd('\0');
            if(text.Contains('\0'))return [];
            byte[] bytes=new byte[limit];
            NativeRoleFriends.GameNames.GetEncoder().Convert(text,bytes,true,out _,out int used,out _);
            return bytes.AsSpan(0,used).ToArray();
        }
        catch(Exception error)when(error is ArgumentException or FormatException){return [];}
    }

    // The 100 search reader dccba0 consumes the same row fields as the
    // directory in the 95 reference, but the command is 1445 in this client.
    internal static byte[] WriteSearch(uint total,byte page,Guild[] rows)=>Write(writer=>
    {
        writer.Write((byte)1);writer.Write(total);writer.Write(page);writer.Write((byte)rows.Length);
        foreach(var guild in rows)
        {
            writer.Write(guild.Id);writer.Write(guild.JoinMode);writer.Write(guild.Tags);
            writer.Write(guild.MemberCount);writer.Write(guild.Mark);
            Text(writer,guild.Name);Text(writer,guild.FounderName);Text(writer,guild.Introduction);
            writer.Write(0u);writer.Write((byte)1);writer.Write((byte)1);
        }
    });

    // ACK140/141 at 33ad690, including the extra 100 member fields.
    internal static IEnumerable<(ushort Opcode,byte[] Body)> WriteMembers(Panel panel,uint reference,byte group)
    {
        var representatives=panel.Members.GroupBy(m=>m.Account).ToDictionary(x=>x.Key,x=>x.Min(m=>m.Actor));
        for(int offset=0;offset<panel.Members.Length;offset+=MemberPageSize)
        {
            bool first=offset==0;
            var rows=panel.Members.Skip(offset).Take(MemberPageSize).ToArray();
            yield return (first?Members:MoreMembers,Write(writer=>
            {
                writer.Write((byte)1);writer.Write(panel.Guild.Id);
                if(first){Text(writer,panel.Guild.Name);writer.Write(panel.Guild.MemberCount);}
                writer.Write((ushort)rows.Length);
                foreach(var member in rows)
                {
                    writer.Write((uint)member.Actor);Text(writer,member.Name);Text(writer,member.Memo);
                    writer.Write(member.Level);writer.Write(member.Job);writer.Write(member.Growth);writer.Write(group);
                    writer.Write((byte)0);writer.Write(member.Channel);writer.Write((byte)0);writer.Write((byte)0);writer.Write(member.Rank);
                    writer.Write(0u);writer.Write((uint)representatives[member.Account]);writer.Write((byte)(member.Actor==representatives[member.Account]?1:0));
                    Text(writer,[]);writer.Write((byte)(member.Channel==byte.MaxValue?1:0));writer.Write(group);
                    writer.Write((ushort)0);writer.Write(member.Contribution);writer.Write(0u);writer.Write(member.Lifetime);writer.Write((ushort)0);
                }
                writer.Write(reference);
            }));
        }
    }

    // N70 reader 342a5d0, including the 168-byte role block.
    internal static byte[] WriteInformation(Panel panel,byte group,HallState? hall=null)=>Write(writer=>
    {
        Guild guild=panel.Guild;
        Text(writer,guild.Name);writer.Write((byte)(panel.Rank==1?1:0));writer.Write((byte)0);
        writer.Write(guild.MemberCount);writer.Write((byte)0);Text(writer,guild.Notice);
        writer.Write((byte)1);writer.Write((ushort)0);writer.Write(guild.Mark);writer.Write((uint)Math.Min(guild.Experience,uint.MaxValue));
        Text(writer,guild.FounderName);Text(writer,guild.FounderName);
        writer.Write((ushort)panel.Members.Count(m=>m.Channel!=byte.MaxValue));Text(writer,guild.Introduction);
        foreach(var role in panel.Roles)
        {
            writer.Write(role.Rights);writer.Write(role.Name);writer.Write(new byte[24-role.Name.Length]);
        }
        writer.Write((byte)0);
        writer.Write(0u);writer.Write((byte)0);writer.Write(0u);writer.Write((byte)0);
        writer.Write(new byte[19]);writer.Write(group);writer.Write(guild.Tags);writer.Write(guild.JoinMode);writer.Write(guild.Created);
        writer.Write((uint)(hall?.Tier??1));writer.Write((uint)(hall?.Level??1));writer.Write(guild.Experience);
        writer.Write(0u);writer.Write(hall?.Funds??guild.Funds);writer.Write(hall?.Crystals??0u);writer.Write((byte)0);
    });

    private static byte[] Write(Action<BinaryWriter> build)
    {
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        build(writer);
        return stream.ToArray();
    }

    private static void Text(BinaryWriter writer,byte[] value){writer.Write(value.Length);writer.Write(value);}
}

internal sealed partial class TownMirror
{
    private readonly HashSet<(Guid Peer,ushort Opcode)> guildQueries=[];

    private bool GuildDirectoryCommand(NativeGuildDirectory guilds,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode is not (NativeGuildDirectory.Members or NativeGuildDirectory.Search or NativeGuildDirectory.Refresh)||
           !TryFriendOwner(peer,out var owner)||peer.Reply is null)return false;
        var search=opcode==NativeGuildDirectory.Search?NativeGuildDirectory.ReadSearch(body):null;
        if(opcode==NativeGuildDirectory.Search&&search is null||
           opcode==NativeGuildDirectory.Members&&!NativeGuildDirectory.Padding(body,4)||
           opcode==NativeGuildDirectory.Refresh&&body.Length!=0)return false;
        if(!guildQueries.Add((peer.Id,opcode)))return true;
        ulong generation=peer.SelectionGeneration;
        uint reference=opcode==NativeGuildDirectory.Members?BinaryPrimitives.ReadUInt32LittleEndian(body):0;
        var login=peer.SharedDungeonLogin!;
        _=Publish();
        return true;

        async Task Publish()
        {
            byte[]? listings=null;
            NativeGuildDirectory.Panel? panel=null;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
                if(await login.CheckCurrent(deadline.Token))
                {
                    if(search is not null)listings=await guilds.SearchPage(owner,search,deadline.Token);
                    else panel=await guilds.ReadPanel(owner,deadline.Token);
                }
            }
            catch(Exception error)when(error is IOException or InvalidDataException or JsonException or
                OperationCanceledException or InvalidOperationException or OverflowException or FormatException)
            {diagnostic(new{kind="guild-directory-error",actor=owner.Actor,opcode,error=error.GetType().Name});}
            await gate.WaitAsync();
            try
            {
                if(!Current(peer)||peer.SelectionGeneration!=generation||peer.Actor!=owner.Actor)return;
                if(panel is not null)
                {
                    QueueGuildHall(guilds,peer,0,default);
                    await Send(peer,[(127,[panel.Rank]),(NativeGuildDirectory.Information,NativeGuildDirectory.WriteInformation(panel,owner.Group))]);
                    if(opcode==NativeGuildDirectory.Members)
                        foreach(var (command,response) in NativeGuildDirectory.WriteMembers(panel,reference,owner.Group))await peer.Reply!(command,response);
                }
                else if(opcode!=NativeGuildDirectory.Refresh)await peer.Reply!(opcode,listings??[0,0,0]);
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
            {diagnostic(new{kind="guild-directory-delivery-error",actor=owner.Actor,opcode,error=error.GetType().Name});}
            finally{guildQueries.Remove((peer.Id,opcode));gate.Release();}
        }
    }
}
