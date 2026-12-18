using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed partial class NativeGuildDirectory
{
    internal const ushort GuildDetails=737,CheckJoin=347,Apply=348,CancelApplication=349,Approve=350,Deny=351,Applications=352,Pending=365;
    private const int MemberLimit=300;
    internal sealed record ApplicationResult(Guild Guild,bool Joined);
    internal sealed record Application(ushort Actor,byte[] Name,byte[] Message,byte Job,byte Growth,byte Level,byte Group,uint Created);

    internal static bool ApplicationCommand(ushort opcode)=>opcode is GuildDetails or CheckJoin or Apply or CancelApplication or Approve or Deny or Applications or Pending;

    internal static bool TrySearchName(ReadOnlySpan<byte> body,out string name)
    {
        name="";
        return TryText(ref body,49,false,out name)&&Padding(body,0);
    }

    internal static bool TryApplication(ReadOnlySpan<byte> body,out string name,out string message)
    {
        message="";
        return TryText(ref body,49,false,out name)&&(Padding(body,0)||TryText(ref body,240,true,out message)&&Padding(body,0));
    }

    private static bool TryText(ref ReadOnlySpan<byte> body,int maximum,bool allowEmpty,out string value)
    {
        value="";
        if(body.Length<4)return false;
        int size=BinaryPrimitives.ReadInt32LittleEndian(body);
        if(size<(allowEmpty?0:1)||size>maximum||size>body.Length-4||body.Slice(4,size).Contains((byte)0))return false;
        try{value=NativeRoleFriends.GameNames.GetString(body.Slice(4,size));}
        catch(DecoderFallbackException){return false;}
        body=body[(4+size)..];
        return (allowEmpty||!string.IsNullOrWhiteSpace(value))&&!value.Any(char.IsControl);
    }

    private static string GuildNameMatches(string name)
    {
        string value=NativeRoleFriends.SqlText(name);
        return $"(g.name=convert_to({value},'GBK') OR g.name=convert_to({value},'UTF8'))";
    }

    private static string JoinMember(ushort actor,string account)=>$"""
        WITH joined AS (
          INSERT INTO dfo_social.guild_member_states AS prior(character_id,account_id,revision)
          VALUES({actor},{account},1)
          ON CONFLICT(character_id) DO UPDATE SET revision=prior.revision+1,memo=''::bytea
          WHERE prior.account_id=EXCLUDED.account_id AND prior.blocked_until<=floor(extract(epoch FROM statement_timestamp())*1000)
          RETURNING character_id,account_id,revision)
        INSERT INTO dfo_social.guild_members(character_id,account_id,guild_id,rank,revision)
        SELECT character_id,account_id,chosen,4,revision FROM joined;
        IF NOT FOUND THEN RETURN; END IF;
        """;

    private static string ActivateMemberProgress(ushort actor)=>$"""
        INSERT INTO dfo_social.guild_member_states(character_id,account_id,revision)
        SELECT character_id,account_id,revision FROM dfo_social.guild_members
        WHERE guild_id=chosen AND character_id={actor}
        ON CONFLICT(character_id) DO NOTHING;
        INSERT INTO dfo_social.guild_member_progress AS progress(guild_id,character_id,membership_version)
        SELECT m.guild_id,m.character_id,m.revision FROM dfo_social.guild_members m
        WHERE m.guild_id=chosen AND m.character_id={actor}
        ON CONFLICT(guild_id,character_id) DO UPDATE
        SET membership_version=EXCLUDED.membership_version,active=true
        WHERE NOT progress.active OR progress.membership_version<>EXCLUDED.membership_version;
        """;

    private async Task<Guild?> OneGuild(string query,CancellationToken token)
    {
        string json=await database.Execute($"SELECT COALESCE(json_agg(q),'[]'::json) FROM ({query}) q;",token);
        using var result=JsonDocument.Parse(json);
        return result.RootElement.GetArrayLength()==1?ReadGuild(result.RootElement[0]):null;
    }

    internal Task<Guild?> FindGuild(NativeRoleFriends.Owner owner,string name,CancellationToken token)=>
        OneGuild($"{Fields} WHERE g.active AND {GuildNameMatches(name)} AND {NativeRoleFriends.Owns(owner)} LIMIT 2",token);

    internal Task<Guild?> PendingGuild(NativeRoleFriends.Owner owner,CancellationToken token)=>
        OneGuild($"""
            {Fields} JOIN dfo_social.guild_applications a_req ON a_req.guild_id=g.guild_id
            WHERE g.active AND a_req.character_id={owner.Actor} AND {NativeRoleFriends.Owns(owner)}
            ORDER BY a_req.created_at,a_req.application_id LIMIT 1
            """,token);

    internal async Task<ApplicationResult?> SubmitApplication(NativeRoleFriends.Owner owner,string name,string message,CancellationToken token)
    {
        string json=await database.Execute($$"""
            BEGIN READ WRITE;
            SELECT pg_advisory_xact_lock(419328,0);
            CREATE TEMP TABLE guild_application_result(guild_id bigint,joined boolean) ON COMMIT DROP;
            DO $application$
            DECLARE chosen bigint; chosen_mode smallint; member_account bigint;
            BEGIN
              IF NOT {{NativeRoleFriends.Owns(owner)}} THEN RETURN; END IF;
              SELECT d.account_id INTO member_account FROM dfo_identity.dfo_characters d
                WHERE d.character_id={{owner.Actor}} FOR UPDATE;
              SELECT g.guild_id,COALESCE(s.join_mode,0) INTO chosen,chosen_mode
                FROM dfo_social.dfo_guilds g LEFT JOIN dfo_social.guild_settings s USING(guild_id)
                WHERE g.active AND {{GuildNameMatches(name)}} ORDER BY g.guild_id LIMIT 1 FOR UPDATE OF g;
              IF chosen IS NULL OR chosen_mode NOT IN (0,1) THEN RETURN; END IF;
              IF EXISTS(SELECT FROM dfo_social.guild_members WHERE character_id={{owner.Actor}}) THEN
                IF EXISTS(SELECT FROM dfo_social.guild_members WHERE character_id={{owner.Actor}} AND guild_id=chosen) THEN
                  {{ActivateMemberProgress(owner.Actor)}}
                  INSERT INTO guild_application_result VALUES(chosen,true);
                END IF;
                RETURN;
              END IF;
              IF EXISTS(SELECT FROM dfo_social.guild_member_states WHERE character_id={{owner.Actor}}
                    AND blocked_until>floor(extract(epoch FROM statement_timestamp())*1000)) THEN RETURN; END IF;
              IF chosen_mode=1 THEN
                IF (SELECT count(*) FROM dfo_social.guild_members WHERE guild_id=chosen)>={{MemberLimit}} THEN RETURN; END IF;
                {{JoinMember(owner.Actor,"member_account")}}
                {{ActivateMemberProgress(owner.Actor)}}
                DELETE FROM dfo_social.guild_applications WHERE character_id={{owner.Actor}};
              ELSE
                IF NOT EXISTS(SELECT FROM dfo_social.guild_applications WHERE character_id={{owner.Actor}} AND guild_id=chosen) THEN
                  IF (SELECT count(*) FROM dfo_social.guild_applications WHERE character_id={{owner.Actor}})>=32 THEN RETURN; END IF;
                  INSERT INTO dfo_social.guild_applications(character_id,account_id,guild_id,message,created_at,group_id)
                    VALUES({{owner.Actor}},member_account,chosen,convert_to({{NativeRoleFriends.SqlText(message)}},'GBK'),
                      floor(extract(epoch FROM statement_timestamp())*1000)::bigint,{{owner.Group}});
                END IF;
              END IF;
              UPDATE dfo_social.dfo_guilds SET revision=revision+1 WHERE guild_id=chosen;
              INSERT INTO guild_application_result VALUES(chosen,chosen_mode=1);
            END $application$;
            SELECT COALESCE((SELECT row_to_json(r)::text FROM guild_application_result r),'null');
            COMMIT;
            """,token);
        using var result=JsonDocument.Parse(json.Trim());
        if(result.RootElement.ValueKind!=JsonValueKind.Object)return null;
        uint id=result.RootElement.GetProperty("guild_id").GetUInt32();
        var guild=await OneGuild($"{Fields} WHERE g.active AND g.guild_id={id}",token);
        return guild is null?null:new(guild,result.RootElement.GetProperty("joined").GetBoolean());
    }

    internal async Task<(Guild Guild,Application[] Rows)?> ReadApplications(NativeRoleFriends.Owner owner,CancellationToken token)
    {
        string json=await database.Execute($"""
            WITH member_guild AS ({Fields} JOIN dfo_social.guild_members own ON own.guild_id=g.guild_id
                WHERE g.active AND own.character_id={owner.Actor}
                  AND (g.founder_character_id={owner.Actor} OR own.rank=2) AND {NativeRoleFriends.Owns(owner)}),
            pending AS (
                SELECT d.character_id AS actor,d.name::text AS name,d.job,d.grow_type AS growth,d.level,
                  r.message::text AS message,r.group_id AS region,
                  CASE WHEN r.created_at>4294967295 THEN r.created_at/1000 ELSE r.created_at END AS created
                FROM member_guild g JOIN dfo_social.guild_applications r ON r.guild_id=g.id
                JOIN dfo_identity.dfo_characters d ON d.character_id=r.character_id AND d.account_id=r.account_id
                WHERE d.delete_flag=0 ORDER BY r.created_at,r.application_id LIMIT 128)
            SELECT json_build_object('guild',(SELECT row_to_json(g) FROM member_guild g),
              'pending',COALESCE((SELECT json_agg(pending) FROM pending),'[]'::json));
            """,token);
        using var result=JsonDocument.Parse(json);
        if(result.RootElement.GetProperty("guild").ValueKind!=JsonValueKind.Object)return null;
        var rows=result.RootElement.GetProperty("pending").EnumerateArray().Select(row=>new Application(row.GetProperty("actor").GetUInt16(),
            Name(row,"name",30),Name(row,"message",240),row.GetProperty("job").GetByte(),row.GetProperty("growth").GetByte(),
            row.GetProperty("level").GetByte(),row.GetProperty("region").GetByte(),ToUInt(row,"created"))).ToArray();
        return (ReadGuild(result.RootElement.GetProperty("guild")),rows);
    }

    internal async Task<uint> DecideApplication(NativeRoleFriends.Owner owner,ushort target,byte group,bool approve,CancellationToken token)
    {
        if(target==0||owner.Actor==target||group!=owner.Group)return 0;
        string result=await database.Execute($$"""
            BEGIN READ WRITE;
            SELECT pg_advisory_xact_lock(419328,0);
            CREATE TEMP TABLE guild_application_result(guild_id bigint) ON COMMIT DROP;
            DO $application$
            DECLARE chosen bigint; target_account bigint;
            BEGIN
              IF NOT {{NativeRoleFriends.Owns(owner)}} THEN RETURN; END IF;
              SELECT g.guild_id INTO chosen FROM dfo_social.dfo_guilds g JOIN dfo_social.guild_members own USING(guild_id)
                WHERE g.active AND own.character_id={{owner.Actor}} AND (g.founder_character_id={{owner.Actor}} OR own.rank=2)
                FOR UPDATE OF g;
              IF chosen IS NULL THEN RETURN; END IF;
              SELECT d.account_id INTO target_account
                FROM dfo_identity.dfo_characters d JOIN dfo_social.guild_applications r
                  ON r.character_id=d.character_id AND r.account_id=d.account_id
                WHERE d.character_id={{target}} AND d.delete_flag=0 AND r.guild_id=chosen AND r.group_id={{group}} FOR UPDATE OF d,r;
              IF target_account IS NULL THEN RETURN; END IF;
              IF {{(approve?"true":"false")}} THEN
                IF EXISTS(SELECT FROM dfo_social.guild_members WHERE character_id={{target}}) OR
                    (SELECT count(*) FROM dfo_social.guild_members WHERE guild_id=chosen)>={{MemberLimit}} OR
                    EXISTS(SELECT FROM dfo_social.guild_member_states WHERE character_id={{target}}
                      AND blocked_until>floor(extract(epoch FROM statement_timestamp())*1000)) THEN RETURN; END IF;
                {{JoinMember(target,"target_account")}}
                {{ActivateMemberProgress(target)}}
                DELETE FROM dfo_social.guild_applications WHERE character_id={{target}};
              ELSE
                DELETE FROM dfo_social.guild_applications WHERE guild_id=chosen AND character_id={{target}};
              END IF;
              UPDATE dfo_social.dfo_guilds SET revision=revision+1 WHERE guild_id=chosen;
              INSERT INTO guild_application_result VALUES(chosen);
            END $application$;
            SELECT COALESCE((SELECT guild_id FROM guild_application_result),0);
            COMMIT;
            """,token);
        return uint.TryParse(result.Trim(),out uint id)?id:0;
    }

    internal async Task<bool> CancelPending(NativeRoleFriends.Owner owner,uint guildId,CancellationToken token)
    {
        string result=await database.Execute($"""
            BEGIN READ WRITE;
            SELECT pg_advisory_xact_lock(419328,0);
            WITH removed AS (DELETE FROM dfo_social.guild_applications WHERE character_id={owner.Actor}
               AND guild_id={guildId} AND {NativeRoleFriends.Owns(owner)} RETURNING 1)
            SELECT count(*) FROM removed;
            COMMIT;
            """,token);
        return result.Trim()=="1";
    }

    internal static byte[] DetailsReply(Guild guild)=>Write(writer=>
    {
        writer.Write((byte)1);writer.Write(guild.Id);Text(writer,guild.Name);writer.Write(guild.MemberCount);
        Text(writer,guild.FounderName);writer.Write(0u);
        byte[] tags=Enumerable.Range(0,7).Where(i=>(guild.Tags&(1u<<i))!=0).Select(i=>(byte)i).ToArray();
        writer.Write((byte)tags.Length);writer.Write(tags);Text(writer,guild.Introduction);
        writer.Write(guild.JoinMode);writer.Write(guild.Tags);writer.Write(0u);writer.Write(guild.Created);
        writer.Write((uint)MemberLimit);writer.Write(0u);writer.Write((byte)1);writer.Write((byte)1);
    });

    internal static byte[] JoinCheckReply(Guild guild)=>Write(writer=>
    {
        writer.Write((byte)1);Text(writer,guild.Name);Text(writer,guild.FounderName);
        writer.Write((uint)guild.MemberCount);writer.Write((uint)MemberLimit);writer.Write(guild.JoinMode);
    });

    internal static byte[] AppliedReply(Guild guild)=>Write(writer=>
    {
        writer.Write((byte)1);writer.Write(guild.Id);Text(writer,guild.Name);Text(writer,guild.FounderName);
        writer.Write((uint)guild.MemberCount);writer.Write(guild.JoinMode);
    });

    internal static byte[] PendingNotice(Guild? guild)=>guild is null?[0]:Write(writer=>
    {
        writer.Write((byte)1);writer.Write(guild.Id);Text(writer,guild.Name);Text(writer,guild.FounderName);
        writer.Write(0u);writer.Write((uint)guild.MemberCount);writer.Write((byte)0);Text(writer,guild.Introduction);
    });

    internal static byte[] ApplicationListReply(Application[] rows)=>Write(writer=>
    {
        writer.Write((byte)1);writer.Write((uint)rows.Length);
        foreach(var row in rows)
        {
            writer.Write((uint)row.Actor);Text(writer,row.Name);writer.Write(row.Job);writer.Write(row.Growth);
            writer.Write(row.Level);writer.Write((byte)0);Text(writer,row.Message);writer.Write(row.Created);
            writer.Write((byte)0);writer.Write(row.Group);
        }
    });

    internal static byte[] JoinedNotice(Guild guild,ushort actor,byte[] name)=>Write(writer=>
    {
        writer.Write(guild.Id);writer.Write((uint)actor);Text(writer,guild.Name);Text(writer,name);
    });

    internal NativeTownDirectory.Entry? OnlineActor(ushort actor,byte group)=>town.FindActor(actor,group);
}

internal sealed partial class TownMirror
{
    private bool GuildApplicationCommand(NativeGuildDirectory guilds,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(!NativeGuildDirectory.ApplicationCommand(opcode)||!TryFriendOwner(peer,out var owner)||peer.Reply is null)return false;
        if(!guildQueries.Add((peer.Id,opcode)))return true;
        ulong generation=peer.SelectionGeneration;
        var login=peer.SharedDungeonLogin!;
        _=Process();
        return true;

        async Task Process()
        {
            byte[] response=[0,23,0];
            var notices=new List<(ushort Opcode,byte[] Body)>();
            ushort notifyActor=0;
            bool notifyNewMember=false;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var token=deadline.Token;
                if(await login.CheckCurrent(token)&&peer.SelectionGeneration==generation)
                {
                    switch(opcode)
                    {
                        case NativeGuildDirectory.GuildDetails:
                        case NativeGuildDirectory.CheckJoin:
                            if(NativeGuildDirectory.TrySearchName(body,out var name)&&await guilds.FindGuild(owner,name,token) is {} guild)
                                response=opcode==NativeGuildDirectory.GuildDetails?NativeGuildDirectory.DetailsReply(guild):NativeGuildDirectory.JoinCheckReply(guild);
                            break;
                        case NativeGuildDirectory.Apply:
                            if(NativeGuildDirectory.TryApplication(body,out var intended,out var message)&&
                               await guilds.SubmitApplication(owner,intended,message,token) is {} applied)
                            {
                                response=NativeGuildDirectory.AppliedReply(applied.Guild);
                                if(applied.Joined&&await guilds.ReadPanel(owner,token) is {} member)
                                    notices.AddRange(Joined(member,owner));
                                else if(!applied.Joined)
                                    notices.Add((308,NativeGuildDirectory.PendingNotice(applied.Guild)));
                                notifyActor=applied.Guild.Founder;
                            }
                            break;
                        case NativeGuildDirectory.CancelApplication:
                            if(NativeGuildDirectory.Padding(body,4)&&await guilds.CancelPending(owner,U32(body,0),token))
                            {
                                response=[1];
                                notices.Add((308,NativeGuildDirectory.PendingNotice(await guilds.PendingGuild(owner,token))));
                            }
                            break;
                        case NativeGuildDirectory.Applications:
                            response=body.Length==0&&await guilds.ReadApplications(owner,token) is {} applications?
                                NativeGuildDirectory.ApplicationListReply(applications.Rows):[0,36,0];
                            break;
                        case NativeGuildDirectory.Approve:
                        case NativeGuildDirectory.Deny:
                            bool approve=opcode==NativeGuildDirectory.Approve;
                            int width=approve?5:8;
                            if(!NativeGuildDirectory.Padding(body,width))break;
                            uint target=U32(body,0);
                            uint region=approve?body[4]:U32(body,4);
                            if(target is >0 and <=ushort.MaxValue&&region<=byte.MaxValue&&
                               await guilds.DecideApplication(owner,(ushort)target,(byte)region,approve,token)!=0)
                            {
                                response=[1,..body.AsSpan(0,width)];
                                notifyActor=(ushort)target;
                                notifyNewMember=approve;
                            }
                            else if(approve)response=[0,23,0,..body.AsSpan(0,width)];
                            break;
                        case NativeGuildDirectory.Pending:
                            if(body.Length==0)notices.Add((308,NativeGuildDirectory.PendingNotice(await guilds.PendingGuild(owner,token))));
                            break;
                    }
                }
            }
            catch(Exception error)when(error is IOException or InvalidDataException or JsonException or OperationCanceledException or
                InvalidOperationException or FormatException or OverflowException)
            {diagnostic(new{kind="guild-application-error",actor=owner.Actor,opcode,error=error.GetType().Name,utc=DateTimeOffset.UtcNow});}
            await gate.WaitAsync();
            try
            {
                if(!Current(peer)||peer.SelectionGeneration!=generation||peer.Actor!=owner.Actor)return;
                if(opcode!=NativeGuildDirectory.Pending)await peer.Reply!(opcode,response);
                if(notices.Count!=0)await Send(peer,notices);
                diagnostic(new{kind="guild-application-result",actor=owner.Actor,opcode,accepted=response[0]==1,utc=DateTimeOffset.UtcNow});
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
            {diagnostic(new{kind="guild-application-delivery-error",actor=owner.Actor,opcode,error=error.GetType().Name,utc=DateTimeOffset.UtcNow});}
            finally{guildQueries.Remove((peer.Id,opcode));gate.Release();}
            if(notifyActor!=0&&notifyActor!=owner.Actor&&guilds.OnlineActor(notifyActor,owner.Group) is {} targetEntry)
                await targetEntry.Mirror.RefreshGuildApplication(guilds,targetEntry,opcode==NativeGuildDirectory.Apply,notifyNewMember);
        }
    }

    private async Task RefreshGuildApplication(NativeGuildDirectory guilds,NativeTownDirectory.Entry target,bool founder,bool joined)
    {
        NativeRoleFriends.Owner owner;
        await gate.WaitAsync();
        try
        {
            if(target.Generation!=target.Peer.SelectionGeneration||!TryFriendOwner(target.Peer,out owner)||owner.Actor!=target.Actor)return;
        }
        finally{gate.Release();}
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token=deadline.Token;
            if(founder)
            {
                if(await guilds.ReadApplications(owner,token) is not {} list)return;
                await gate.WaitAsync();
                try
                {
                    if(Current(target.Peer)&&target.Peer.SelectionGeneration==target.Generation&&target.Peer.Reply is {} reply)
                        await reply(NativeGuildDirectory.Applications,NativeGuildDirectory.ApplicationListReply(list.Rows));
                }
                finally{gate.Release();}
            }
            else if(joined&&await guilds.ReadPanel(owner,token) is {} member)
            {
                await gate.WaitAsync();
                try
                {
                    if(Current(target.Peer)&&target.Peer.SelectionGeneration==target.Generation)
                        await Send(target.Peer,Joined(member,owner));
                }
                finally{gate.Release();}
            }
            else await DeliverNamedChat(target,NativeGuildDirectory.PendingNotice(await guilds.PendingGuild(owner,token)),308);
        }
        catch(Exception error)when(error is IOException or InvalidDataException or JsonException or OperationCanceledException or
            InvalidOperationException or FormatException or OverflowException)
        {diagnostic(new{kind="guild-application-refresh-error",actor=target.Actor,error=error.GetType().Name,utc=DateTimeOffset.UtcNow});}
    }

    private static (ushort Opcode,byte[] Body)[] Joined(NativeGuildDirectory.Panel panel,NativeRoleFriends.Owner owner)=>
        [(58,NativeGuildDirectory.JoinedNotice(panel.Guild,owner.Actor,NativeRoleFriends.GameNames.GetBytes(owner.Name))),
         (127,[panel.Rank]),(70,NativeGuildDirectory.WriteInformation(panel,owner.Group)),(308,[0])];
}
