using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed partial class NativeGuildDirectory
{
    internal const ushort HallQuery=1761,HallAction=1762;
    private const uint Guardian=400001060;
    internal const uint Trainer=400001064;
    private const string HallTables="dnf100_compat_social.guild_hall_state";
    private const string NpcTable="dnf100_compat_social.guild_hall_npcs";
    private readonly SemaphoreSlim hallSetup=new(1,1);
    private bool hallTablesReady;

    // Costs, prerequisites and timers from the 100 PVF etc/guildreform.etc.
    private const string UpgradeRequirements="ARRAY[[10,10,10,10],[1,1,1,1],[4,4,4,4],[6,6,6,5],[2,2,2,0],[1,1,1,0],[10,10,9,0],[8,8,7,0]]";
    private const string GuildThresholds="""
        [150000,305250,465934,632241,804370,982523,1166911,1357753,1555274,1759709,
         2394478,3051465,3731446,4435226,5163638,5917545,6697839,7505443,8341313,9206439,
         11892654,14672886,17550427,20528681,23611175,26801556,30103600,33521215,37058447,40719483,
         49139864,57854958,66875081,76210908,85873489,95874260,106225059,116938135,128026169,139502284,
         159298583,179787752,200994042,222942552,245659260,269171053,293505758,318692178,344760123,371740446]
        """;

    internal sealed record HallState(uint Guild,int Error,byte[] Npcs,byte[] Benefits,int Tier,int Level,uint Funds,uint Crystals)
    {
        internal byte[]? Training {get;init;}
        internal (ushort Opcode,byte[] Body)[] Notices=>Training is null?
            [(1819,Npcs),(1821,Benefits)]:[(1819,Npcs),(1821,Benefits),(1822,Training)];
        internal uint GuardianBuff => Tier is >=0 and <=4 ? (uint)(1276+Tier) : 0;
    }

    internal readonly record struct HallOrder(uint Action,uint Npc,uint Option)
    {
        internal static HallOrder? Parse(ReadOnlySpan<byte> body)
        {
            if(!Padding(body,69))return null;
            return new(BinaryPrimitives.ReadUInt32LittleEndian(body[13..]),
                BinaryPrimitives.ReadUInt32LittleEndian(body[17..]),BinaryPrimitives.ReadUInt32LittleEndian(body[21..]));
        }

        internal static uint[]? ParseTrainingSelection(ReadOnlySpan<byte> body)
        {
            if(!Padding(body,69)||BinaryPrimitives.ReadUInt32LittleEndian(body[17..])!=0||
               body.Slice(37,32).IndexOfAnyExcept((byte)0)>=0)return null;
            var selected=new List<uint>(4);
            uint categories=0;
            bool ended=false;
            for(int i=21;i<37;i+=4)
            {
                uint benefit=BinaryPrimitives.ReadUInt32LittleEndian(body[i..]);
                if(benefit==0){ended=true;continue;}
                if(ended||benefit is <5001 or >5016)return null;
                uint category=1u<<((int)(benefit-5001)/4);
                if((categories&category)!=0)return null;
                categories|=category;
                selected.Add(benefit);
            }
            return selected.ToArray();
        }
    }

    private async Task EnsureHallTables(CancellationToken token)
    {
        await hallSetup.WaitAsync(token);
        try
        {
            if(hallTablesReady)return;
            await database.Execute($"""
                BEGIN READ WRITE;
                SELECT pg_advisory_xact_lock(419328,1);
                CREATE SCHEMA IF NOT EXISTS dnf100_compat_social;
                CREATE TABLE IF NOT EXISTS {HallTables}(
                    guild_id bigint PRIMARY KEY REFERENCES dfo_social.dfo_guilds(guild_id),
                    crystals integer NOT NULL DEFAULT 0 CHECK(crystals BETWEEN 0 AND 5000),
                    craft_id integer NOT NULL DEFAULT 0,
                    craft_amount integer NOT NULL DEFAULT 0 CHECK(craft_amount BETWEEN 0 AND 10),
                    craft_until bigint NOT NULL DEFAULT 0 CHECK(craft_until BETWEEN 0 AND 2147483647),
                    CHECK((craft_id=0 AND craft_amount=0 AND craft_until=0) OR
                      (craft_id IN (1004,1009,1014,1019,1024) AND craft_amount>0 AND craft_until>0))
                );
                CREATE TABLE IF NOT EXISTS {NpcTable}(
                    guild_id bigint NOT NULL REFERENCES {HallTables}(guild_id),npc integer NOT NULL CHECK(npc BETWEEN 400001060 AND 400001067),
                    level integer NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 5),
                    upgrade_until bigint NOT NULL DEFAULT 0 CHECK(upgrade_until BETWEEN 0 AND 2147483647),
                    contract_until bigint NOT NULL DEFAULT 0 CHECK(contract_until BETWEEN 0 AND 2147483647),
                    PRIMARY KEY(guild_id,npc)
                );
                CREATE TABLE IF NOT EXISTS dnf100_compat_social.guild_training_unlocks(
                    guild_id bigint NOT NULL REFERENCES {HallTables}(guild_id),
                    character_id bigint NOT NULL REFERENCES dfo_identity.dfo_characters(character_id),
                    benefit integer NOT NULL CHECK(benefit BETWEEN 5001 AND 5016),
                    selected boolean NOT NULL DEFAULT false,
                    PRIMARY KEY(guild_id,character_id,benefit)
                );
                CREATE UNIQUE INDEX IF NOT EXISTS guild_training_one_selected_per_category
                    ON dnf100_compat_social.guild_training_unlocks(guild_id,character_id,((benefit-5001)/4))
                    WHERE selected;
                COMMIT;
                """,token);
            hallTablesReady=true;
        }
        finally{hallSetup.Release();}
    }

    internal async Task<HallState?> ReadHall(NativeRoleFriends.Owner owner,HallOrder order,CancellationToken token,
        uint[]? trainingSelection=null)
    {
        // Most players have no guild. Avoid installing hall state for strangers.
        string authority=$"g.active AND m.character_id={owner.Actor} AND {NativeRoleFriends.Owns(owner)}";
        string belongs=await database.Execute($"""
            SELECT EXISTS(SELECT FROM dfo_social.guild_members m JOIN dfo_social.dfo_guilds g USING(guild_id) WHERE {authority});
            """,token);
        if(belongs.Trim()!="t")return null;
        await EnsureHallTables(token);
        string trainingList=trainingSelection is null?"NULL":$"ARRAY[{string.Join(",",trainingSelection)}]::integer[]";
        string json=await database.Execute($$"""
            BEGIN READ WRITE;
            CREATE TEMP TABLE guild_hall_result(value json) ON COMMIT DROP;
            DO $hall$
            #variable_conflict use_variable
            DECLARE
              g_id bigint; is_founder boolean; permitted boolean; req_levels integer[][]:={{UpgradeRequirements}};
              cur_epoch bigint:=floor(extract(epoch FROM statement_timestamp()));
              funds bigint; exp_amount bigint; hall_level integer; tier integer; crystals integer;
              craft integer; craft_amount integer; craft_due bigint;
              npc_id integer; npc_level integer; npc_due bigint; contract_due bigint;
              required_level integer; required_tier integer; cost integer; crystal_cost integer;
              price_level integer; contract_days integer; result integer:=0; target_due bigint;
              action bigint:={{order.Action}}; npc_arg bigint:={{order.Npc}}; opt bigint:={{order.Option}};
              chosen_training integer[]:={{trainingList}}; trainer_level integer; trainer_until bigint;
            BEGIN
              SELECT g.guild_id,(g.founder_character_id=m.character_id),
                (g.founder_character_id=m.character_id OR COALESCE((r.rights & 262144)<>0,m.rank=2))
                INTO g_id,is_founder,permitted
                FROM dfo_social.guild_members m JOIN dfo_social.dfo_guilds g USING(guild_id)
                LEFT JOIN dfo_social.guild_roles r ON r.guild_id=g.guild_id AND r.rank=m.rank
                WHERE {{authority}} FOR UPDATE OF g,m;
              IF g_id IS NULL THEN RETURN; END IF;
              INSERT INTO {{HallTables}}(guild_id) VALUES(g_id) ON CONFLICT DO NOTHING;
              SELECT h.crystals,h.craft_id,h.craft_amount,h.craft_until INTO crystals,craft,craft_amount,craft_due
                FROM {{HallTables}} h WHERE guild_id=g_id FOR UPDATE;
              IF craft<>0 AND craft_due<=cur_epoch THEN
                crystals:=crystals+craft_amount;
                craft:=0;craft_amount:=0;craft_due:=0;
              END IF;
              UPDATE {{NpcTable}} SET level=level+1,upgrade_until=0
                WHERE guild_id=g_id AND upgrade_until BETWEEN 1 AND cur_epoch AND level<5;
              SELECT COALESCE((SELECT level FROM {{NpcTable}} WHERE guild_id=g_id AND npc={{Guardian}}),1)-1 INTO tier;
              SELECT COALESCE(p.funds,0),COALESCE(p.experience,0) INTO funds,exp_amount
                FROM dfo_social.dfo_guild_progress p WHERE guild_id=g_id FOR UPDATE;
              funds:=COALESCE(funds,0);exp_amount:=COALESCE(exp_amount,0);
              SELECT LEAST(10,1+count(*)) INTO hall_level
                FROM json_array_elements_text('{{GuildThresholds}}'::json) WITH ORDINALITY e(threshold,i)
                WHERE i BETWEEN tier*10+1 AND tier*10+10 AND threshold::bigint<=exp_amount;
              IF tier=0 THEN
                hall_level:=GREATEST(hall_level,COALESCE((SELECT level FROM dfo_social.guild_halls WHERE guild_id=g_id),1));
              END IF;
              SELECT COALESCE(n.level,1),COALESCE(n.contract_until,0) INTO trainer_level,trainer_until
                FROM (SELECT 1) dummy LEFT JOIN {{NpcTable}} n ON n.guild_id=g_id AND n.npc=400001064;
              IF action IN (1,2) THEN
                result:=CASE WHEN action=2 THEN 95 ELSE 14 END;
                IF npc_arg BETWEEN {{Guardian}} AND {{Guardian+7}} AND permitted AND
                   (action<>1 OR npc_arg<>{{Guardian}} OR is_founder) THEN
                  npc_id:=npc_arg;
                  SELECT COALESCE(n.level,1),COALESCE(n.upgrade_until,0),COALESCE(n.contract_until,0)
                    INTO npc_level,npc_due,contract_due FROM (SELECT 1) dummy
                    LEFT JOIN {{NpcTable}} n ON n.guild_id=g_id AND n.npc=npc_id;
                  IF action=1 AND opt=0 AND npc_level<=(CASE WHEN npc_id<{{Guardian+4}} THEN 4 ELSE 3 END) THEN
                    price_level:=npc_level+CASE WHEN npc_id<{{Guardian+4}} THEN 0 ELSE 1 END;
                    required_tier:=CASE WHEN npc_id={{Guardian}} THEN price_level-1 ELSE price_level END;
                    required_level:=req_levels[npc_id-{{Guardian}}+1][npc_level];
                    cost:=(ARRAY[100000,200000,300000,500000])[price_level];
                    crystal_cost:=(ARRAY[1,15,30,50])[price_level];
                    IF npc_due<>0 THEN result:=18;
                    ELSIF (tier>required_tier OR tier=required_tier AND hall_level>=required_level)
                      AND funds>=cost AND crystals>=crystal_cost THEN
                      npc_due:=cur_epoch+(ARRAY[5,7,10,15])[price_level]*86400;
                      crystals:=crystals-crystal_cost;
                      result:=0;
                    END IF;
                  ELSIF action=2 AND npc_id>={{Guardian+4}} AND opt BETWEEN 0 AND 2 AND tier>=npc_level THEN
                    contract_days:=(ARRAY[1,7,15])[opt+1];
                    cost:=(ARRAY[3000,6000,10000,15000])[npc_level]*contract_days;
                    target_due:=GREATEST(cur_epoch,contract_due)+contract_days*86400;
                    IF funds>=cost AND target_due<=cur_epoch+90*86400 THEN
                      contract_due:=target_due;
                      result:=0;
                    END IF;
                  END IF;
                  IF result=0 THEN
                    funds:=funds-cost;
                    UPDATE dfo_social.dfo_guild_progress SET funds=dfo_guild_progress.funds-cost,revision=revision+1 WHERE guild_id=g_id;
                    INSERT INTO {{NpcTable}}(guild_id,npc,level,upgrade_until,contract_until)
                      VALUES(g_id,npc_id,npc_level,npc_due,contract_due)
                      ON CONFLICT(guild_id,npc) DO UPDATE SET upgrade_until=EXCLUDED.upgrade_until,contract_until=EXCLUDED.contract_until;
                  END IF;
                END IF;
              ELSIF action IN (4,5) THEN
                result:=14;
                npc_level:=tier+1;
                IF permitted AND npc_arg=0 THEN
                  IF action=5 AND craft=opt THEN
                    craft:=0;craft_amount:=0;craft_due:=0;result:=0;
                  ELSIF action=4 AND opt=999+npc_level*5 AND craft=0 AND NOT EXISTS(SELECT FROM {{NpcTable}}
                      WHERE guild_id=g_id AND npc={{Guardian}} AND upgrade_until<>0) THEN
                    cost:=(ARRAY[10000,30000,50000,100000,200000])[npc_level];
                    craft_amount:=(ARRAY[1,3,5,7,10])[npc_level];
                    IF funds>=cost AND crystals+craft_amount<=5000 THEN
                      funds:=funds-cost;
                      UPDATE dfo_social.dfo_guild_progress SET funds=dfo_guild_progress.funds-cost,revision=revision+1 WHERE guild_id=g_id;
                      craft:=opt;craft_due:=cur_epoch+86400;result:=0;
                    ELSE craft_amount:=0;result:=17;
                    END IF;
                  END IF;
                END IF;
              ELSIF action=6 THEN
                result:=14;
                IF npc_arg=0 AND chosen_training IS NOT NULL AND trainer_until>cur_epoch AND NOT EXISTS(
                    SELECT FROM unnest(chosen_training) AS requested(benefit)
                    WHERE (requested.benefit-5001)%4+1>trainer_level OR NOT EXISTS(
                        SELECT FROM dnf100_compat_social.guild_training_unlocks owned
                        WHERE owned.guild_id=g_id AND owned.character_id={{owner.Actor}} AND owned.benefit=requested.benefit)) THEN
                  UPDATE dnf100_compat_social.guild_training_unlocks SET selected=false
                    WHERE guild_id=g_id AND character_id={{owner.Actor}} AND selected;
                  UPDATE dnf100_compat_social.guild_training_unlocks SET selected=true
                    WHERE guild_id=g_id AND character_id={{owner.Actor}} AND benefit=ANY(chosen_training);
                  result:=0;
                END IF;
              ELSIF action<>0 THEN result:=14;
              END IF;
              UPDATE {{HallTables}} s SET crystals=crystals,craft_id=craft,craft_amount=craft_amount,craft_until=craft_due
                WHERE s.guild_id=g_id AND (s.crystals,s.craft_id,s.craft_amount,s.craft_until) IS DISTINCT FROM
                  (crystals,craft,craft_amount,craft_due);
              INSERT INTO guild_hall_result SELECT json_build_object('guild',g_id,'error',result,'tier',tier,'level',hall_level,
                'funds',funds,'crystals',crystals,'craft',craft,'craftUntil',craft_due,
                'npcs',(SELECT COALESCE(json_agg(row_to_json(n)),'[]'::json) FROM {{NpcTable}} n WHERE n.guild_id=g_id),
                'training',(SELECT json_agg(CASE WHEN (items.benefit-5001)%4+1>trainer_level THEN 0
                      WHEN owned.selected THEN 3 WHEN owned.benefit IS NOT NULL THEN 2 ELSE 1 END ORDER BY items.benefit)
                    FROM generate_series(5001,5016) items(benefit)
                    LEFT JOIN dnf100_compat_social.guild_training_unlocks owned
                      ON owned.guild_id=g_id AND owned.character_id={{owner.Actor}} AND owned.benefit=items.benefit));
            END $hall$;
            SELECT COALESCE((SELECT value FROM guild_hall_result),'null'::json);
            COMMIT;
            """,token);
        using var data=JsonDocument.Parse(json);
        if(data.RootElement.ValueKind!=JsonValueKind.Object)return null;
        var row=data.RootElement;
        var npcState=row.GetProperty("npcs").EnumerateArray().ToDictionary(x=>x.GetProperty("npc").GetUInt32());
        var npcs=Write(writer=>
        {
            for(uint id=Guardian;id<Guardian+8;id++)
            {
                bool found=npcState.TryGetValue(id,out var npc);
                writer.Write(id);
                writer.Write(found?npc.GetProperty("level").GetUInt32():1u);
                writer.Write(found?npc.GetProperty("upgrade_until").GetUInt32():0u);
                writer.Write(found?npc.GetProperty("contract_until").GetUInt32():0u);
            }
        });
        var benefits=new byte[1080];
        BinaryPrimitives.WriteUInt32LittleEndian(benefits,row.GetProperty("craft").GetUInt32());
        BinaryPrimitives.WriteUInt32LittleEndian(benefits.AsSpan(8),row.GetProperty("craftUntil").GetUInt32());
        return new HallState(row.GetProperty("guild").GetUInt32(),row.GetProperty("error").GetInt32(),npcs,benefits,
            row.GetProperty("tier").GetInt32(),row.GetProperty("level").GetInt32(),
            row.GetProperty("funds").GetUInt32(),row.GetProperty("crystals").GetUInt32())
        {
            Training=row.GetProperty("training").EnumerateArray().Select(value=>value.GetByte()).ToArray()
        };
    }

    internal static byte[] HallResult(uint action,int error)=>Write(writer=>
    {writer.Write((byte)1);writer.Write(action);writer.Write(error);});

    internal static (int Coins,int Gold) TrainingPrice(uint benefit)=>((benefit-5001)%4) switch
    {
        0=>(200,300000),
        1=>(400,500000),
        2=>(600,800000),
        _=>(1000,1500000)
    };
}

internal sealed partial class TownMirror
{
    // NotiPacketType100CN assigns the buff add/remove pair to 488 and 489.
    internal static (ushort Opcode,byte[] Body)[] GuardianBuffNotices(uint previous,uint current,bool rebuild=false)
    {
        if(previous==current&&!rebuild)return [];
        var notices=new List<(ushort Opcode,byte[] Body)>(2);
        if(previous!=0)
        {
            byte[] remove=new byte[5];
            remove[0]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(remove.AsSpan(1),previous);
            notices.Add((489,remove));
        }
        if(current!=0)
        {
            byte[] add=new byte[17];
            add[0]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(add.AsSpan(1),current);
            notices.Add((488,add));
        }
        return notices.ToArray();
    }

    private bool GuildHallCommand(NativeGuildDirectory guilds,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode==NativeGuildDirectory.HallQuery&&body.Length==0)
            return QueueGuildHall(guilds,peer,opcode,default);
        if(opcode!=NativeGuildDirectory.HallAction||NativeGuildDirectory.HallOrder.Parse(body) is not {} order)return false;
        if(order.Action==6)
            return QueueGuildHall(guilds,peer,opcode,order,NativeGuildDirectory.HallOrder.ParseTrainingSelection(body));
        if(order.Action is 1 or 2 or 4 or 5&&body.AsSpan(25,44).IndexOfAnyExcept((byte)0)<0&&
           (order.Action is 1 or 2||order.Option is 1004 or 1009 or 1014 or 1019 or 1024))
            return QueueGuildHall(guilds,peer,opcode,order);
        return false;
    }

    private async Task<bool> GuildTrainingPurchaseCommand(NativeGuildDirectory guilds,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode!=NativeGuildDirectory.HallAction||NativeGuildDirectory.HallOrder.Parse(body) is not {Action:3} order||
           order.Npc is not (0 or NativeGuildDirectory.Trainer)||order.Option is <5001 or >5016||
           body.AsSpan(25,44).IndexOfAnyExcept((byte)0)>=0||peer.Reply is not {} reply||
           !TryFriendOwner(peer,out var owner))return false;
        if(auction is not {} market||peer.GuildHallRoute.ForHall(peer.Town,peer.Area) is not {} route||
           !CanStartAssetHandoff(peer,route)||!peer.AuthenticatedTrade||!peer.TradeInventory.Ready||
           goldTrades.ContainsKey(peer.Id)||guildQueries.Contains((peer.Id,opcode)))
        {
            await reply(opcode,NativeGuildDirectory.HallResult(3,21));
            diagnostic(new{kind="guild-training-purchase-unavailable",actor=peer.Actor,peer.Town,peer.Area,order.Option,utc=DateTimeOffset.UtcNow});
            return true;
        }
        NativeTradeSelection selection;
        try{selection=market.Owners.SelectedOwner(peer);}
        catch(InvalidDataException){await reply(opcode,NativeGuildDirectory.HallResult(3,21));return true;}
        ulong generation=peer.SelectionGeneration;
        int expansion=peer.TradeInventory.Expansion,status=21;
        var handoff=BeginAssetHandoff(peer,async token=>
        {
            status=await guilds.PurchaseTraining(owner,selection,peer.Id,market.Owners,expansion,order.Option,token);
        },publishInventory:true,guildRoute:route);
        _=Publish();
        return true;

        async Task Publish()
        {
            try
            {
                await handoff.Completion;
                await gate.WaitAsync();
                try
                {
                    if(!Current(peer)||peer.SelectionGeneration!=generation)return;
                    await reply(opcode,NativeGuildDirectory.HallResult(3,status));
                    diagnostic(new{kind="guild-training-purchase",actor=peer.Actor,order.Option,status,utc=DateTimeOffset.UtcNow});
                    if(status==0)QueueGuildHall(guilds,peer,0,default);
                }
                finally{gate.Release();}
            }
            catch(Exception error)when(error is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
            {diagnostic(new{kind="guild-training-purchase-error",actor=owner.Actor,order.Option,error=error.GetType().Name,utc=DateTimeOffset.UtcNow});}
        }
    }

    private bool QueueGuildHall(NativeGuildDirectory guilds,MirrorPeer peer,ushort opcode,NativeGuildDirectory.HallOrder order,
        uint[]? trainingSelection=null)
    {
        if(!TryFriendOwner(peer,out var owner)||peer.Reply is null||!peer.Ready||!peer.Located||peer.RaidChannel is not null||
           dungeonSessions.TryGetValue(peer.Id,out var run)&&run.CurrentStage!=SharedDungeonSession.Stage.Returned)return false;
        if(!guildQueries.Add((peer.Id,opcode)))return true;
        ulong generation=peer.SelectionGeneration;
        var login=peer.SharedDungeonLogin!;
        _=Process();
        return true;

        async Task Process()
        {
            NativeGuildDirectory.HallState? hall=null;
            NativeGuildDirectory.Panel? panel=null;
            bool readCompleted=false;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(7));
                if(await login.CheckCurrent(deadline.Token)&&peer.SelectionGeneration==generation)
                {
                    hall=await guilds.ReadHall(owner,order,deadline.Token,trainingSelection);
                    if(hall is not null)panel=await guilds.ReadPanel(owner,deadline.Token);
                    readCompleted=true;
                }
            }
            catch(Exception error)when(error is IOException or InvalidDataException or JsonException or OperationCanceledException or
                InvalidOperationException or FormatException or OverflowException)
            {diagnostic(new{kind="guild-hall-error",actor=owner.Actor,opcode,order.Action,error=error.GetType().Name});}
            await gate.WaitAsync();
            try
            {
                if(!Current(peer)||peer.SelectionGeneration!=generation||peer.Actor!=owner.Actor)return;
                if(opcode==NativeGuildDirectory.HallAction)
                    await peer.Reply!(opcode,NativeGuildDirectory.HallResult(order.Action,hall?.Error??(order.Action==2?95:14)));
                else if(opcode==NativeGuildDirectory.HallQuery)await peer.Reply!(opcode,hall is null?[0,1,0]:[1]);
                if(hall is not null&&panel?.Guild.Id==hall.Guild&&
                   (opcode==NativeGuildDirectory.HallAction||!guildQueries.Contains((peer.Id,NativeGuildDirectory.HallAction))))
                {
                    uint buff=hall.GuardianBuff;
                    bool refreshBuff=peer.GuardianBuffNeedsTownRestore||opcode==NativeGuildDirectory.HallQuery;
                    if(await Send(peer,[(70,NativeGuildDirectory.WriteInformation(panel,owner.Group,hall)),..hall.Notices,
                        ..GuardianBuffNotices(peer.GuardianBuff,buff,refreshBuff)]))
                    {
                        peer.GuardianBuff=buff;
                        peer.GuardianBuffNeedsTownRestore=false;
                    }
                    diagnostic(new{kind="guild-hall-result",id=peer.Id,actor=owner.Actor,hall.Guild,opcode,
                        action=order.Action,npc=order.Npc,option=order.Option,error=hall.Error,
                        guardianBuff=peer.GuardianBuff,utc=DateTimeOffset.UtcNow});
                }
                else if(readCompleted&&hall is null&&peer.GuardianBuff!=0&&
                    await Send(peer,GuardianBuffNotices(peer.GuardianBuff,0)))
                {
                    peer.GuardianBuff=0;
                    peer.GuardianBuffNeedsTownRestore=false;
                }
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
            {diagnostic(new{kind="guild-hall-delivery-error",actor=owner.Actor,opcode,error=error.GetType().Name});}
            finally{guildQueries.Remove((peer.Id,opcode));gate.Release();}
        }
    }
}
