using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxBattleStoreR26(SqliteConnectionFactory factory)
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_progress_r26(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            cleared INTEGER NOT NULL DEFAULT 0 CHECK(cleared BETWEEN 0 AND 34359738367),
            paid_cell INTEGER NOT NULL DEFAULT -1 CHECK(paid_cell BETWEEN -1 AND 34),
            token TEXT NOT NULL DEFAULT '');
        """;
    public const string HuntDdl = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_hunt_r27(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            reset_at INTEGER NOT NULL CHECK(reset_at>0),
            credits INTEGER NOT NULL CHECK(credits BETWEEN 0 AND 2147483647));
        """;

    public const string RegionHistoryDdl = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_region_state_r1800(
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            region INTEGER NOT NULL CHECK(region >= 0),
            preset INTEGER NOT NULL CHECK(preset >= 0),
            visible INTEGER NOT NULL CHECK(visible BETWEEN 0 AND 34359738367),
            cleared INTEGER NOT NULL CHECK(cleared BETWEEN 0 AND 34359738367),
            PRIMARY KEY(account_id, region));
        """;

    public static void EnsureTables(SqliteConnection db)
    {
        using var cmd=db.CreateCommand();
        cmd.CommandText=Ddl + HuntDdl + RegionHistoryDdl + Cn110ParadoxStoreR25.RelicDdl + Cn110ParadoxStoreR25.RelicReplayDdlR90 + HuntReplayDdlR85 + SettlementReplayDdlR87 + AbandonReplayDdlR98;
        cmd.ExecuteNonQuery();
        Cn110ParadoxStoreR25.EnsureRelicColumns(db, cmd.Transaction);
    }

    private static void EnsureRegionHistoryTable(SqliteConnection db, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = RegionHistoryDdl;
        cmd.ExecuteNonQuery();
    }

    public sealed record Board(int Region,int Preset,long Visible,long Cleared,int Center,int Side,int Discovery,int Paid,long PaidBy);
    public sealed record Entry(long Account,long Character,int Region,int Preset,int Cell,Guid Token);
    public sealed record BagDelivery(IReadOnlyList<CashShopDelivery> NewItems, IReadOnlyList<InventoryStackUpdate> Updates);
    public enum CompleteResult
    {
        Invalid = 0,
        Committed = 1,
        Replayed = 2,
        InventoryConflict = 3
    }
    private static Board Read(SqliteCommand cmd)
    {
        cmd.CommandText="""
            SELECT region,preset,visible,IFNULL(cleared,0),center_tickets,side_tickets,discovery_tickets,IFNULL(paid_cell,-1),
                IFNULL(CAST(substr(token,1,instr(token,':')-1) AS INTEGER),0)
            FROM cn110_paradox_board_r25 b LEFT JOIN cn110_paradox_progress_r26 p USING(account_id)
            WHERE b.account_id=$a AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        using var row=cmd.ExecuteReader();
        if (!row.Read()) throw new InvalidDataException("请先输入 #pdx 生成当前账号的棋盘。");
        return new(row.GetInt32(0),row.GetInt32(1),row.GetInt64(2),row.GetInt64(3),row.GetInt32(4),row.GetInt32(5),
            row.GetInt32(6),row.GetInt32(7),row.GetInt64(8));
    }
    private static SqliteCommand Command(SqliteConnection db,SqliteTransaction? tx,long account,long character)
    {
        var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);
        return cmd;
    }
    public Board Snapshot(long account,long character)
    {
        using var db=factory.Open();
        using var cmd=Command(db,null,account,character);
        return Read(cmd);
    }

    public Cn110ParadoxStoreR25.RelicSnapshot? ReadRelic(long account, long character) =>
        new Cn110ParadoxStoreR25(factory).ReadRelic(account, character);

    public string DecideRelic(long account, long character, bool keepNew) =>
        DecideRelicSlot(account, character, keepNew ? 0 : 3);

    public string DecideRelicSlot(long account, long character, int slot)
    {
        var storeR25 = new Cn110ParadoxStoreR25(factory);
        var snap = storeR25.ReadRelic(account, character);
        if (snap != null && string.IsNullOrEmpty(snap.Held) && !string.IsNullOrEmpty(snap.Pending) && (slot <= 0 || slot >= 3))
        {
            using var db = factory.Open();
            Cn110ParadoxStoreR25.EnsureRelicColumns(db);
            using var tx = db.BeginTransaction(deferred: false);
            using var q = Command(db, tx, account, character);
            q.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
            if (q.ExecuteScalar() == null) throw new InvalidDataException("当前角色不可用。");
            q.Parameters.AddWithValue("$ticket", snap.Ticket);
            if (slot <= 0)
            {
                q.CommandText = "UPDATE cn110_paradox_relic_r30 SET held=pending,pending='' WHERE account_id=$a AND ticket=$ticket AND held='' AND pending<>''";
                if (q.ExecuteNonQuery() != 1)
                    return "本次选择已失效，请重新查看 #pdx relic。";
                tx.Commit();
                return "已将新遗物装备至第1遗物槽。";
            }
            q.CommandText = string.IsNullOrEmpty(snap.Held1) && string.IsNullOrEmpty(snap.Held2)
                ? "DELETE FROM cn110_paradox_relic_r30 WHERE account_id=$a AND ticket=$ticket AND held='' AND held1='' AND held2='' AND pending<>''"
                : "UPDATE cn110_paradox_relic_r30 SET pending='' WHERE account_id=$a AND ticket=$ticket AND held='' AND pending<>''";
            if (q.ExecuteNonQuery() != 1)
                return "本次选择已失效，请重新查看 #pdx relic。";
            tx.Commit();
            return "已放弃新遗物，原有遗物保留。";
        }
        return storeR25.DecideRelicSlot(account, character, slot);
    }

    public (int Region, int Area, int Bookmark) ReadBookmark(long account, long character)
    {
        using var db = factory.Open();
        using var cmd = Command(db, null, account, character);
        cmd.CommandText = """
            SELECT region, area, bookmark
            FROM cn110_paradox_board_r25
            WHERE account_id=$a AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)) : (0, 0, -1);
    }

    public Dictionary<int, (int Preset, long Visible, long Cleared)> ReadRegionStates(long account, long character, int startRegion, int count)
    {
        var result = new Dictionary<int, (int Preset, long Visible, long Cleared)>();
        using var db = factory.Open();
        EnsureRegionHistoryTable(db);
        using var cmd = Command(db, null, account, character);
        cmd.Parameters.AddWithValue("$start", startRegion);
        cmd.Parameters.AddWithValue("$end", startRegion + count);
        cmd.CommandText = """
            SELECT region, preset, visible, cleared
            FROM cn110_paradox_region_state_r1800
            WHERE account_id=$a AND region >= $start AND region < $end
              AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
            result[r.GetInt32(0)] = (r.GetInt32(1), r.GetInt64(2), r.GetInt64(3));
        var active = Snapshot(account, character);
        if (active.Region >= startRegion && active.Region < startRegion + count)
            result[active.Region] = (active.Preset, active.Visible, active.Cleared);
        return result;
    }

    public bool SwitchRegion(long account, long character, int targetRegion, int maxRegionCount, Func<int, int> randomPreset, bool updateBookmark)
    {
        const long centers = (1L << 3) | (1L << 10) | (1L << 17) | (1L << 24) | (1L << 31);
        using var db = factory.Open();
        EnsureRegionHistoryTable(db);
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = Command(db, tx, account, character);
        var b = Read(cmd);
        cmd.CommandText = "SELECT COALESCE(MAX(region), 0) FROM cn110_paradox_region_state_r1800 WHERE account_id=$a";
        int maxUnlocked = Math.Max(b.Region, Convert.ToInt32(cmd.ExecuteScalar()));
        if (targetRegion < 0 || targetRegion >= maxRegionCount)
        {
            tx.Commit();
            return false;
        }
        if (targetRegion == b.Region)
        {
            if (updateBookmark && targetRegion < 5)
            {
                cmd.Parameters.AddWithValue("$bm", targetRegion);
                cmd.CommandText = "UPDATE cn110_paradox_board_r25 SET bookmark=$bm WHERE account_id=$a";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return true;
        }
        if (targetRegion <= maxUnlocked && b.Paid < 0)
        {
            using (var save = Command(db, tx, account, character))
            {
                save.Parameters.AddWithValue("$r", b.Region);
                save.Parameters.AddWithValue("$p", b.Preset);
                save.Parameters.AddWithValue("$v", b.Visible);
                save.Parameters.AddWithValue("$cl", b.Cleared);
                save.CommandText = """
                    INSERT INTO cn110_paradox_region_state_r1800(account_id,region,preset,visible,cleared)
                    VALUES($a,$r,$p,$v,$cl)
                    ON CONFLICT(account_id,region) DO UPDATE SET
                        preset=excluded.preset, visible=excluded.visible, cleared=excluded.cleared
                    """;
                save.ExecuteNonQuery();
            }
            int nextPreset;
            long nextVisible;
            long nextCleared;
            using (var load = Command(db, tx, account, character))
            {
                load.Parameters.AddWithValue("$tr", targetRegion);
                load.CommandText = "SELECT preset, visible, cleared FROM cn110_paradox_region_state_r1800 WHERE account_id=$a AND region=$tr";
                using var rr = load.ExecuteReader();
                if (rr.Read())
                {
                    nextPreset = rr.GetInt32(0);
                    nextVisible = rr.GetInt64(1);
                    nextCleared = rr.GetInt64(2);
                }
                else
                {
                    nextPreset = randomPreset(targetRegion);
                    nextVisible = centers;
                    nextCleared = 0L;
                }
            }
            using (var upd = Command(db, tx, account, character))
            {
                upd.Parameters.AddWithValue("$r", targetRegion);
                upd.Parameters.AddWithValue("$p", nextPreset);
                upd.Parameters.AddWithValue("$v", nextVisible);
                upd.CommandText = updateBookmark && targetRegion < 5
                    ? "UPDATE cn110_paradox_board_r25 SET region=$r, preset=$p, visible=$v, area=0, bookmark=$r WHERE account_id=$a"
                    : "UPDATE cn110_paradox_board_r25 SET region=$r, preset=$p, visible=$v, area=0 WHERE account_id=$a";
                upd.ExecuteNonQuery();
            }
            using (var prog = Command(db, tx, account, character))
            {
                prog.Parameters.AddWithValue("$cl", nextCleared);
                prog.CommandText = """
                    INSERT INTO cn110_paradox_progress_r26(account_id,cleared,paid_cell,token) VALUES($a,$cl,-1,'')
                    ON CONFLICT(account_id) DO UPDATE SET cleared=excluded.cleared
                    """;
                prog.ExecuteNonQuery();
            }
            tx.Commit();
            return true;
        }
        if (updateBookmark && targetRegion < 5)
        {
            cmd.Parameters.AddWithValue("$area", targetRegion);
            cmd.CommandText = "UPDATE cn110_paradox_board_r25 SET area=$area, bookmark=$area WHERE account_id=$a";
            cmd.ExecuteNonQuery();
            tx.Commit();
            return true;
        }
        tx.Commit();
        return false;
    }

    public bool ReconcileOrphanedPaidR1777(long account,long character)
    {
        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:false);
        using var cmd=Command(db,tx,account,character);
        var board=Read(cmd);
        if(board.Paid<0) return false;

        cmd.CommandText="SELECT token FROM cn110_paradox_progress_r26 WHERE account_id=$a AND paid_cell>=0";
        string token=Convert.ToString(cmd.ExecuteScalar()) ?? "";
        int separator=token.IndexOf(':');
        long owner=0;
        bool valid=separator>0 && separator<token.Length-1 &&
            long.TryParse(token.AsSpan(0,separator),out owner) && owner==board.PaidBy;
        string run=valid ? token[(separator+1)..] : "";
        if(valid)
        {
            cmd.Parameters.AddWithValue("$owner",owner);
            cmd.Parameters.AddWithValue("$run",run);
            cmd.CommandText="""
                SELECT EXISTS(
                    SELECT 1 FROM character_adventure_state s
                    JOIN character c ON c.character_id=s.character_id
                    WHERE c.account_id=$a AND c.character_id=$owner
                      AND s.run_id=$run AND s.closed=0)
                """;
            if(Convert.ToInt32(cmd.ExecuteScalar())==1) return false;
        }

        cmd.Parameters.AddWithValue("$token",token);
        cmd.CommandText="""
            UPDATE cn110_paradox_progress_r26 SET paid_cell=-1,token=''
            WHERE account_id=$a AND paid_cell>=0 AND token=$token
            """;
        if(cmd.ExecuteNonQuery()!=1) throw new InvalidOperationException("Paradox orphan reconciliation changed");
        tx.Commit();
        return true;
    }
    public Entry Admit(long account,long character,Board expected,int cell,bool freeTickets = false,
        bool requireRelicSlot=false, Func<Entry,AdventureCheckpoint?>? adventureR460=null,
        IReadOnlyList<string>? consumeRelics = null)
    {
        if (cell is <0 or >=35) throw new ArgumentOutOfRangeException(nameof(cell));
        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:false);
        using var cmd=Command(db,tx,account,character);
        var b=Read(cmd);
        long bit=1L<<cell;
        if (b.Region!=expected.Region || b.Preset!=expected.Preset || b.Visible!=expected.Visible || b.Cleared!=expected.Cleared)
            throw new InvalidDataException("棋盘已更新，请查看后重试。");
        if ((b.Visible&bit)==0 || (b.Cleared&bit)!=0) throw new InvalidDataException("节点尚未揭示或已经通关。");
        if (b.Paid>=0 && (b.Paid!=cell || b.PaidBy!=character))
            throw new InvalidDataException("已有已付券节点。请用原角色重进，或输入 #pdx x 放弃。");
        if(requireRelicSlot)
        {
            cmd.CommandText="SELECT 1 FROM cn110_paradox_relic_r30 WHERE account_id=$a AND pending<>''";
            if(cmd.ExecuteScalar()!=null) throw new InvalidDataException("请先用 #pdx relic 处理待选遗物。");
        }
        cmd.Parameters.AddWithValue("$area",cell/7);
        cmd.CommandText="UPDATE cn110_paradox_board_r25 SET area=$area WHERE account_id=$a";
        if(cmd.ExecuteNonQuery()!=1) throw new InvalidOperationException("Paradox selected area changed");
        if(b.Paid==cell)
        {
            Guid replayToken=ReplayEntryTokenR104(db,tx,account,character,cell);
            ApplyAdventureR460(db,tx,character,
                new(account,character,b.Region,b.Preset,cell,replayToken),adventureR460);
            tx.Commit();
            return new(account,character,b.Region,b.Preset,cell,replayToken);
        }
        var token=Guid.NewGuid();
        bool center=cell%7==3;
        if (b.Paid!=cell && !freeTickets)
        {
            if ((center?b.Center:b.Side)<1) throw new InvalidDataException(center?"中心券不足。":"支线券不足。");
            cmd.CommandText=center?"UPDATE cn110_paradox_board_r25 SET center_tickets=center_tickets-1 WHERE account_id=$a":
                "UPDATE cn110_paradox_board_r25 SET side_tickets=side_tickets-1 WHERE account_id=$a";
            cmd.ExecuteNonQuery();
        }
        if (consumeRelics != null && consumeRelics.Count > 0)
        {
            using (var pendingCheck = Command(db, tx, account, character))
            {
                pendingCheck.CommandText = "SELECT 1 FROM cn110_paradox_relic_r30 WHERE account_id=$a AND pending<>''";
                if (pendingCheck.ExecuteScalar() != null)
                    throw new InvalidDataException("请先用 #pdx relic 处理待选遗物。");
            }
            Cn110ParadoxStoreR25.ConsumeRelics(db, tx, account, consumeRelics);
        }
        cmd.CommandText="""
            INSERT INTO cn110_paradox_progress_r26(account_id,paid_cell,token) VALUES($a,$cell,$token)
            ON CONFLICT(account_id) DO UPDATE SET paid_cell=excluded.paid_cell,token=excluded.token
            """;
        cmd.Parameters.AddWithValue("$cell",cell);cmd.Parameters.AddWithValue("$token",$"{character}:{token:N}");
        cmd.ExecuteNonQuery();
        cmd.CommandText="DELETE FROM cn110_paradox_abandon_receipt_r98 WHERE account_id=$a";
        cmd.ExecuteNonQuery();
        ApplyAdventureR460(db,tx,character,
            new(account,character,b.Region,b.Preset,cell,token),adventureR460);
        tx.Commit();
        return new(account,character,b.Region,b.Preset,cell,token);
    }

    private static void ApplyAdventureR460(SqliteConnection db, SqliteTransaction tx, long character,
        Entry entry, Func<Entry,AdventureCheckpoint?>? factoryR460)
    {
        if (factoryR460?.Invoke(entry) is not { } checkpoint) return;
        SqliteAdventureStore.Validate(checkpoint);
        if (checkpoint.ExpectedRevision != -1 || checkpoint.Closed ||
            checkpoint.RunId != entry.Token.ToString("N") ||
            (!SqliteAdventureStore.Apply(db,tx,character,checkpoint) &&
             !SqliteAdventureStore.Matches(db,tx,character,checkpoint)))
            throw new InvalidOperationException("Paradox atomic adventure checkpoint changed");
    }

    public string Abandon(long account,long character)
    {
        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:false);
        using var cmd=Command(db,tx,account,character);
        var b=Read(cmd);
        if(b.Paid<0)
        {
            if(TryReplayAbandonR98(db,tx,account,character,out string replay)) { tx.Commit(); return replay; }
            return "没有待完成的付券节点。";
        }
        if(b.PaidBy!=character)
        {
            cmd.Parameters.AddWithValue("$owner",b.PaidBy);
            cmd.CommandText="SELECT 1 FROM character WHERE character_id=$owner AND account_id=$a";
            if(cmd.ExecuteScalar()!=null) return "请用支付入场券的角色放弃。";
        }
        cmd.CommandText="SELECT token FROM cn110_paradox_progress_r26 WHERE account_id=$a AND paid_cell>=0 AND token<>''";
        string token=Convert.ToString(cmd.ExecuteScalar()) ?? "";
        if(token.Length<34) throw new InvalidDataException("待完成节点令牌无效。");
        cmd.Parameters.AddWithValue("$token",token);
        cmd.CommandText="UPDATE cn110_paradox_progress_r26 SET paid_cell=-1,token='' WHERE account_id=$a AND paid_cell>=0 AND token=$token";
        if(cmd.ExecuteNonQuery()!=1) throw new InvalidOperationException("Paradox abandon state changed");
        int separator=token.IndexOf(':');
        if(separator>0 && separator<token.Length-1 &&
            long.TryParse(token.AsSpan(0,separator),out long tokenOwner))
        {
            using var closeAdv=db.CreateCommand();
            closeAdv.Transaction=tx;
            closeAdv.Parameters.AddWithValue("$advOwner",tokenOwner);
            closeAdv.Parameters.AddWithValue("$advRun",token[(separator+1)..]);
            closeAdv.CommandText="UPDATE character_adventure_state SET revision=revision+1,closed=1 WHERE character_id=$advOwner AND run_id=$advRun AND closed=0";
            closeAdv.ExecuteNonQuery();
        }
        const string response="已放弃当前节点，已用入场券不返还。";
        SaveAbandonReceiptR98(db,tx,account,character,b.Paid,token,response,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        tx.Commit();
        return response;
    }

    public int HuntQuota(long account, long character, long reset)
    {
        using var db = factory.Open();
        using var cmd = Command(db,null,account,character);
        cmd.Parameters.AddWithValue("$reset",reset);
        cmd.CommandText = """
            SELECT credits FROM cn110_paradox_hunt_r27
            WHERE account_id=$a AND reset_at=$reset AND EXISTS
                (SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public bool Hunt(long account, long character, long now, long reset, CharacterFatigueConsumption fatigue, MailAttachment reward)
    {
        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:false);
        using var cmd=Command(db,tx,account,character);
        if (TryReplayHuntR85(db,tx,account,character,reset,reward))
        {
            tx.Commit();
            return false;
        }
        cmd.Parameters.AddWithValue("$reset",reset);
        cmd.Parameters.AddWithValue("$nowMs",checked(now*1000));
        cmd.Parameters.AddWithValue("$untilMs",checked(reset*1000));
        cmd.CommandText = """
            INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms)
            SELECT character_id,'paradox-hunt-daily',$untilMs FROM character WHERE account_id=$a AND character_id=$c
            ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=$untilMs WHERE until_ms<=$nowMs
            """;
        if (cmd.ExecuteNonQuery()!=1) throw new InvalidDataException("本角色今天的讨伐次数已用完。");
        cmd.CommandText = "UPDATE cn110_paradox_hunt_r27 SET credits=credits-1 WHERE account_id=$a AND reset_at=$reset AND credits>0";
        if (cmd.ExecuteNonQuery()!=1) throw new InvalidDataException("本业务日没有账号讨伐额度，请先通关偏离的千海之天。");
        if (!SqliteFatigueStore.Apply(db,tx,new(account,character),fatigue))
            throw new InvalidDataException("疲劳已变更，请重新发起讨伐。");
        Guid huntMailReq = new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"paradox-hunt:{account}:{character}:{reset}")).AsSpan(0, 16));
        if (!SqliteInventoryStore.QueueMail(db,tx,account,character,huntMailReq,"迷宫讨伐",[reward],now,checked(now+30L*86400)))
            throw new InvalidDataException("讨伐奖励未能投递，请检查邮箱空间。");
        SaveHuntReceiptR85(db,tx,account,character,reset,reward,now);
        tx.Commit();
        return true;
    }

    public bool Complete(Entry entry,MailAttachment? reward,int center,int side,int discovery,
        int nextRegion,int nextPreset,long now,long huntReset = 0,string? relic=null)
    {
        CompleteResult result = CompleteWithDelivery(
            entry, reward, bagDelivery: null, center, side, discovery,
            nextRegion, nextPreset, now, huntReset, relic);
        return result is CompleteResult.Committed or CompleteResult.Replayed;
    }

    public CompleteResult CompleteWithDelivery(Entry entry,MailAttachment? reward,BagDelivery? bagDelivery,
        int center,int side,int discovery,int nextRegion,int nextPreset,long now,long huntReset = 0,string? relic=null)
    {
        if (bagDelivery != null)
        {
            InventoryStackUpdates.Validate(bagDelivery.Updates);
            if (bagDelivery.NewItems.Count > 1024 ||
                bagDelivery.NewItems.Select(d => d.Address).Distinct().Count() != bagDelivery.NewItems.Count ||
                bagDelivery.NewItems.Any(d => d.Item == 0 || d.Address.Slot < 0 || d.State.Length != 212) ||
                (reward != null && bagDelivery.NewItems.Count == 0 && bagDelivery.Updates.Count == 0))
            {
                throw new ArgumentException("Invalid paradox bag delivery", nameof(bagDelivery));
            }
        }

        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:false);
        if (TryReplaySettlementR87(db,tx,entry))
        {
            tx.Commit();
            return CompleteResult.Replayed;
        }
        using var cmd=Command(db,tx,entry.Account,entry.Character);
        var b=Read(cmd);
        if (b.Region!=entry.Region || b.Preset!=entry.Preset || b.Paid!=entry.Cell) return CompleteResult.Invalid;
        long mask=b.Cleared | (1L<<entry.Cell);
        const long centers=(1L<<3)|(1L<<10)|(1L<<17)|(1L<<24)|(1L<<31);
        bool advance=(b.Cleared&centers)!=centers && (mask&centers)==centers;
        int targetPreset=nextPreset;
        long targetVisible=centers;
        long targetCleared=0L;
        if (advance)
        {
            EnsureRegionHistoryTable(db, tx);
            if (nextRegion != b.Region)
            {
                using var loadNext = Command(db, tx, entry.Account, entry.Character);
                loadNext.Parameters.AddWithValue("$nr", nextRegion);
                loadNext.CommandText = "SELECT preset, visible, cleared FROM cn110_paradox_region_state_r1800 WHERE account_id=$a AND region=$nr";
                using var rr = loadNext.ExecuteReader();
                if (rr.Read())
                {
                    targetPreset = rr.GetInt32(0);
                    targetVisible = rr.GetInt64(1);
                    targetCleared = rr.GetInt64(2);
                }
            }
        }
        cmd.Parameters.AddWithValue("$mask",advance?targetCleared:mask);
        cmd.Parameters.AddWithValue("$token",$"{entry.Character}:{entry.Token:N}");
        cmd.CommandText="UPDATE cn110_paradox_progress_r26 SET cleared=$mask,paid_cell=-1,token='' WHERE account_id=$a AND token=$token";
        if (cmd.ExecuteNonQuery()!=1) return CompleteResult.Invalid;
        if (relic!=null)
        {
            cmd.Parameters.AddWithValue("$relic",relic);
            cmd.CommandText=Cn110ParadoxStoreR25.AwardRelic;
            if (cmd.ExecuteNonQuery()!=1) throw new InvalidDataException("已有待选遗物，请先处理。");
        }
        if (huntReset != 0)
        {
            cmd.Parameters.AddWithValue("$reset",huntReset);
            cmd.CommandText = """
                INSERT INTO cn110_paradox_hunt_r27(account_id,reset_at,credits) VALUES($a,$reset,1)
                ON CONFLICT(account_id) DO UPDATE SET reset_at=$reset,
                    credits=CASE WHEN reset_at=$reset THEN credits+1 ELSE 1 END
                WHERE reset_at<=$reset
                """;
            if (cmd.ExecuteNonQuery()!=1) throw new InvalidDataException("业务日异常，讨伐额度未变更。");
        }
        if (bagDelivery != null)
        {
            if (!InventoryStackUpdates.Apply(db, tx, entry.Character, bagDelivery.Updates))
                return CompleteResult.InventoryConflict;
            for (int i = 0; i < bagDelivery.NewItems.Count; i++)
            {
                CashShopDelivery delivery = bagDelivery.NewItems[i];
                using var check = db.CreateCommand();
                check.Transaction = tx;
                check.Parameters.AddWithValue("$id", entry.Character);
                check.Parameters.AddWithValue("$space", delivery.Address.Space);
                check.Parameters.AddWithValue("$slot", delivery.Address.Slot);
                check.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$id AND space=$space AND slot=$slot";
                if (Convert.ToInt64(check.ExecuteScalar()) != 0L)
                    return CompleteResult.InventoryConflict;
                check.Parameters.AddWithValue("$key", $"paradox:{entry.Token:N}:{i}");
                check.Parameters.AddWithValue("$item", delivery.Item);
                check.Parameters.AddWithValue("$state", delivery.State);
                check.Parameters.AddWithValue("$sockets", delivery.Sockets);
                check.Parameters.AddWithValue("$auxiliary", delivery.Auxiliary);
                check.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($id,$key,$item,$space,$slot,$state,$sockets,$auxiliary)";
                check.ExecuteNonQuery();
            }
            SqliteAccountMaterialStore.Normalize(db, tx, entry.Account);
            try
            {
                SqliteAccountCommonItemStore.NormalizeAll(db, tx, entry.Account);
            }
            catch (InvalidDataException ex) when (ex.Message == "Account common staging changed during normalization")
            {
                return CompleteResult.InventoryConflict;
            }
        }
        else if (reward!=null && !SqliteInventoryStore.QueueMail(db,tx,entry.Account,entry.Character,entry.Token,
                "悖论迷宫",[reward],now,checked(now+30L*86400)))
            throw new InvalidDataException("奖励邮件未能投递。");
        cmd.Parameters.AddWithValue("$center",center);cmd.Parameters.AddWithValue("$side",side);cmd.Parameters.AddWithValue("$disc",discovery);
        cmd.CommandText="UPDATE cn110_paradox_board_r25 SET center_tickets=center_tickets+$center,side_tickets=side_tickets+$side,discovery_tickets=discovery_tickets+$disc";
        if (advance)
        {
            using (var hist = Command(db, tx, entry.Account, entry.Character))
            {
                hist.Parameters.AddWithValue("$hr", b.Region);
                hist.Parameters.AddWithValue("$hp", b.Preset);
                hist.Parameters.AddWithValue("$hv", b.Visible);
                hist.Parameters.AddWithValue("$hcl", mask);
                hist.CommandText = """
                    INSERT INTO cn110_paradox_region_state_r1800(account_id,region,preset,visible,cleared)
                    VALUES($a,$hr,$hp,$hv,$hcl)
                    ON CONFLICT(account_id,region) DO UPDATE SET
                        preset=excluded.preset, visible=excluded.visible, cleared=excluded.cleared
                    """;
                hist.ExecuteNonQuery();
            }
            cmd.Parameters.AddWithValue("$region",nextRegion);cmd.Parameters.AddWithValue("$preset",targetPreset);
            cmd.Parameters.AddWithValue("$visible",targetVisible);
            cmd.CommandText+=",region=$region,preset=$preset,visible=$visible,area=0,bookmark=-1";
        }
        cmd.CommandText+=" WHERE account_id=$a";cmd.ExecuteNonQuery();
        SaveSettlementReceiptR87(db,tx,entry,reward,center,side,discovery,nextRegion,targetPreset,huntReset,relic,now);
        tx.Commit();return CompleteResult.Committed;
    }
}
