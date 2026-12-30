#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DNF115CN.Persistence;

public sealed record GuildTrainingDefinition(uint Id,int Category,int Tier,int Coins,long Gold,int Value);
public sealed record GuildTrainingState(int Category,uint Id,int Tier,int Value);

public sealed partial class SqliteWindowActivityStore
{
    public sealed record TrainingView(int TrainerLevel,int? Mask,IReadOnlyList<GuildTrainingState> Learned);

    // One snapshot: never join a stale guild's loadout to the role's new membership.
    public TrainingView TrainingSelection(long account,long character,long now)
    {
        using var db=factory.Open();using var q=db.CreateCommand();
        q.CommandText="""
            SELECT n.level + CASE WHEN n.upgrade_end>0 AND n.upgrade_end<=$now THEN 1 ELSE 0 END,
                   l.active_mask,t.category,t.training_id,t.tier,t.effect_value
            FROM character c JOIN guild_member m USING(character_id)
            JOIN guild_npc n ON n.guild_id=m.guild_id AND n.npc_id=400001064 AND n.contract_end>$now
            LEFT JOIN character_guild_training_loadout l ON l.character_id=c.character_id AND l.guild_id=m.guild_id
            LEFT JOIN character_guild_training t ON t.character_id=c.character_id AND t.guild_id=m.guild_id
            WHERE c.character_id=$c AND c.account_id=$a ORDER BY t.category
            """;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$now",now);
        using var r=q.ExecuteReader();var rows=new List<GuildTrainingState>();int level=0;int? mask=null;
        while(r.Read())
        {
            level=Math.Clamp(r.GetInt32(0),0,4);mask=r.IsDBNull(1)?null:r.GetInt32(1);
            if(!r.IsDBNull(2))rows.Add(new(r.GetInt32(2),checked((uint)r.GetInt64(3)),r.GetInt32(4),r.GetInt32(5)));
        }
        return new(level,mask,rows);
    }

    // Legacy profiles used N2 for speed and attributes. Never project them twice.
    public IReadOnlyList<GuildTrainingState> GuildTraining(long account,long character,long now)
    {
        var view=TrainingSelection(account,character,now);
        return view.Mask.HasValue?Array.Empty<GuildTrainingState>():view.Learned.Where(x=>x.Tier<=view.TrainerLevel).ToArray();
    }

    public sealed partial class Session
    {
        // [SERVER_POLICY] Incremental learning per category. A previous tier is retained
        // while membership or the trainer contract is inactive. Rebuying learned tiers is free.
        // Coin inventory, gold, highest learned tiers and the C1763 receipt share this transaction.
        public WindowOutcome PurchaseGuildTraining(IReadOnlyList<GuildTrainingDefinition> requested,bool confirmTraining,
            byte[] digest,ushort sequence,long epoch,byte[] canonicalRequest,Func<long> unixNow,
            Func<InventoryItemRecord,bool> currentCoin)
        {
            if((confirmTraining ? requested.Count!=1 : requested.Count>4) || digest.Length!=32 || epoch<0 || canonicalRequest.Length!=57
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(canonicalRequest.AsSpan(1))!=(confirmTraining?3u:6u))
                return new(false,"训练请求无效",Code:"invalid");
            long guild;int trainerLevel;long contractEnd;long now=unixNow();
            using(var q=Query("""
                SELECT m.guild_id,n.level,n.upgrade_end,n.contract_end FROM guild_member m
                LEFT JOIN guild_npc n ON n.guild_id=m.guild_id AND n.npc_id=400001064
                WHERE m.character_id=$c
                """))
            using(var r=q.ExecuteReader())
            {
                if(!r.Read())return new(false,"当前角色尚未加入公会",Code:"membership");
                guild=r.GetInt64(0);
                if(r.IsDBNull(1))return new(false,"公会训练师不可用",Code:"trainer");
                trainerLevel=r.GetInt32(1)+(r.GetInt64(2)>0 && r.GetInt64(2)<=now?1:0);contractEnd=r.GetInt64(3);
            }
            if(now<0 || contractEnd<=now)return new(false,"公会训练师契约未生效",Code:"contract");
            long account=Account();
            using(var q=Query("""
                SELECT guild_id,selection_epoch,request FROM guild_hall_receipt
                WHERE account_id=$p0 AND character_id=$c AND session_digest=$p1 AND sequence=$p2
                """,account,digest,(int)sequence))
            using(var r=q.ExecuteReader())
            {
                if(r.Read())return r.GetInt64(0)==guild && r.GetInt64(1)==epoch && ((byte[])r[2]).AsSpan().SequenceEqual(canonicalRequest)
                    ? new(true,"训练请求已完成",true,"replay") : new(false,"训练请求序号冲突",Code:"conflict");
            }
            var learned=new Dictionary<int,int>();
            using(var q=Query("SELECT category,tier FROM character_guild_training WHERE character_id=$c AND guild_id=$p0",guild))
            using(var r=q.ExecuteReader())while(r.Read())learned.Add(r.GetInt32(0),r.GetInt32(1));
            // Action 3 is a paid confirmation. Action 6 is a complete, free selection.
            // Preserve the active legacy training when first opting into this projection.
            int mask=0;
            if(confirmTraining)
            {
                using var q=Query("SELECT active_mask FROM character_guild_training_loadout WHERE character_id=$c AND guild_id=$p0",guild);
                if(q.ExecuteScalar() is long saved)mask=checked((int)saved);
                else foreach(var pair in learned)mask|=1<<(4*pair.Key+pair.Value-1);
            }
            int coins=0;long gold=0;var upgrades=new Dictionary<int,GuildTrainingDefinition>();
            foreach(var d in requested)
            {
                if(d.Category is <0 or >3 || d.Tier is <1 or >4 || d.Id!=5001u+(uint)(d.Category*4+d.Tier-1)
                    || d.Coins<=0 || d.Gold<=0 || d.Value<=0 || d.Tier>trainerLevel)
                    return new(false,"训练师等级不足或数据无效",Code:"tier");
                int previous=learned.GetValueOrDefault(d.Category);
                if(!confirmTraining)
                {
                    if(d.Tier>previous || (mask & (15<<(d.Category*4)))!=0)
                        return new(false,"仅能选择已学习的训练，每类限一项",Code:"selection");
                    mask|=1<<(d.Category*4+d.Tier-1);
                    continue;
                }
                if(d.Tier<=previous)continue;
                if(d.Tier!=previous+1)return new(false,"须先完成前一级训练",Code:"prerequisite");
                coins=d.Coins;gold=d.Gold;upgrades.Add(d.Category,d);
            }
            if(gold>0 && Change("UPDATE character_wallet SET gold=gold-$p0 WHERE character_id=$c AND gold>=$p0",gold)!=1)
                return new(false,"金币不足",Code:"gold");
            if(coins>0 && !Consume(Enumerable.Repeat(490011648u,coins).ToArray(),2,short.MaxValue,currentCoin))
                return new(false,"公会会员硬币不足",Code:"coins");
            foreach(var d in upgrades.Values)
                if(Change("""
                    INSERT INTO character_guild_training(character_id,guild_id,category,training_id,tier,effect_value,learned_at)
                    VALUES($c,$p0,$p1,$p2,$p3,$p4,$p5)
                    ON CONFLICT(character_id,guild_id,category) DO UPDATE SET
                    training_id=excluded.training_id,tier=excluded.tier,effect_value=excluded.effect_value,learned_at=excluded.learned_at
                    """,guild,d.Category,d.Id,d.Tier,d.Value,now)!=1)throw new InvalidOperationException("Training state write failed");
            if(Change("""
                INSERT INTO character_guild_training_loadout(character_id,guild_id,active_mask)
                VALUES($c,$p0,$p1) ON CONFLICT(character_id,guild_id) DO UPDATE SET active_mask=excluded.active_mask
                """,guild,mask)!=1)throw new InvalidOperationException("Training loadout write failed");
            if(Change("""
                INSERT INTO guild_hall_receipt(account_id,character_id,session_digest,sequence,selection_epoch,guild_id,request,committed_at)
                VALUES($p0,$c,$p1,$p2,$p3,$p4,$p5,$p6)
                """,account,digest,(int)sequence,epoch,guild,canonicalRequest,DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture))!=1)
                throw new InvalidOperationException("Training receipt write failed");
            // The shared runner checks these predicates immediately before committing.
            (paymentChecks??=[]).Add(()=>unixNow()<contractEnd);
            if(!confirmTraining)return new(true,"训练选择已保存",true,"selected",requested.Count);
            return new(true,upgrades.Count==0?"已完成这些训练":"公会训练已保存",true,upgrades.Count==0?"unchanged":"learned",upgrades.Count);
        }
    }
}

public sealed partial class SqliteWindowActivityStore
{
    // Independent personal war points. A single use and its C44 receipt share the same transaction.
    public static bool CreditHonor(Microsoft.Data.Sqlite.SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction tx,
        long account, long character, int count, int? expectedUsed = null)
    {
        if (count is < 1 or > 1000 || expectedUsed < 0) return false;
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.CommandText = """
            INSERT INTO character_guild_honor(character_id, used, points)
            SELECT $c, $n, 10*$n WHERE EXISTS(SELECT 1 FROM character
                WHERE character_id=$c AND account_id=$a AND tutorial_completed=1)
                AND ($expected IS NULL OR $expected=COALESCE((SELECT used FROM character_guild_honor WHERE character_id=$c),0))
            ON CONFLICT(character_id) DO UPDATE SET used=used+$n, points=points+10*$n
                WHERE points<=2147483647-10*$n AND used<=2147483647-$n
            """;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$n",count);q.Parameters.AddWithValue("$expected",(object?)expectedUsed ?? DBNull.Value);
        return q.ExecuteNonQuery()==1;
    }

    public sealed partial class Session
    {
        public (long Guild, int Rank, int Site, int Points, int Used) PersonalWar()
        {
            using var q=Query("""
                SELECT COALESCE(m.guild_id,0),COALESCE(m.rank,0),COALESCE(s.level,0),COALESCE(h.points,0),COALESCE(h.used,0)
                FROM character c LEFT JOIN guild_member m USING(character_id)
                LEFT JOIN character_guild_honor h ON h.character_id=c.character_id
                LEFT JOIN guild_base_site s ON s.guild_id=m.guild_id WHERE c.character_id=$c
                """);
            using var r=q.ExecuteReader();
            if(!r.Read())throw new InvalidOperationException("Guild base owner missing");
            return(r.GetInt64(0),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3),r.GetInt32(4));
        }

        public WindowOutcome BatchHonor(int quantity,int expectedUsed,Func<InventoryItemRecord,bool> current)
        {
            if (quantity is < 1 or > 1000 || expectedUsed < 0 || PersonalWar().Used!=expectedUsed)
                return new(false,"[势力战] 数量或累计件数不符，请用 !war 查询。",Code:"stale");
            if (!Consume(Enumerable.Repeat(1247u,quantity).ToArray(),3,short.MaxValue,current)
                || !CreditHonor(db,tx,Account(),character,quantity,expectedUsed))
                return new(false,"[势力战] 背包荣誉不足或余额已变化。",Code:"honor");
            var after=PersonalWar();
            return new(true,$"[势力战] 使用荣誉{quantity}件，个人战点{after.Points}，累计{after.Used}件。",true,Code:"honor",Value:after.Points);
        }

        public WindowOutcome BuildGuildBase(long expectedGuild,int gold,int points,int tickets,long now,
            Func<InventoryItemRecord,bool> currentTicket)
        {
            var owner=PersonalWar();
            if (expectedGuild<=0 || owner.Guild!=expectedGuild || owner.Rank!=1 || owner.Site!=0 || now<=0
                || gold!=2000000 || points!=6000 || tickets!=3500)
                return new(false,"[势力战] 仅当前会长可首次建造一级基地。",Code:"unavailable");
            if (owner.Points<points)return new(false,"[势力战] 个人战点不足。",Code:"points");
            // A failing step leaves Run without a commit, including any earlier ticket split or wallet change.
            if (!Consume(Enumerable.Repeat(3261u,tickets).ToArray(),3,short.MaxValue,currentTicket))
                return new(false,"[势力战] 势力战券不足。",Code:"tickets");
            if(Change("UPDATE character_wallet SET gold=gold-$p0 WHERE character_id=$c AND gold>=$p0",gold)!=1)
                return new(false,"[势力战] 金币不足。",Code:"gold");
            if(Change("UPDATE character_guild_honor SET points=points-$p0 WHERE character_id=$c AND points>=$p0",points)!=1)
                return new(false,"[势力战] 个人战点不足。",Code:"points");
            if(Change("""
                INSERT INTO guild_base_site(guild_id,level,builder,created_at,gold,points,tickets)
                SELECT $p0,1,$c,$p1,$p2,$p3,$p4 WHERE EXISTS(SELECT 1 FROM guild_member
                    WHERE character_id=$c AND guild_id=$p0 AND rank=1) ON CONFLICT(guild_id) DO NOTHING
                """,expectedGuild,now,gold,points,tickets)!=1)
                return new(false,"[势力战] 基地状态已变化，未扣费。",Code:"unavailable");
            return new(true,$"[势力战] 公会{expectedGuild}已建造一级基地，个人战点{owner.Points-points}。",true,Code:"built",Value:1);
        }
    }
}
