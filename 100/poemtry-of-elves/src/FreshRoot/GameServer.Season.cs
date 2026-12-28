using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task BladeFactAsync(Stream stream, GameSession s, uint dungeon = 0, int raid = 0, int cast = 0)
    {
        if (!IsBladeSongChar(s.Selected) || !BladeSongOpen() || !CurrentPlayer(s) ||
           !BladeSongRestrictions.IsBladeSongChar(s.Selected)) return;
        if(Blade2021.Enabled){
            if(raid is 6 or 7 or 9 && s.Selected.Level>=100)
                await JournalFact(stream,s,b=>Blade2021.Road(b,raid==6?14:raid==7?15:13));
            else if(dungeon!=0)await JournalClear(stream,s);
            return;
        }
        for (int retry = 0; retry < 2; retry++)
        {
            var state = _store.GetBladeSong(s.Account);
            if (state.CharId != s.Selected.Id) return;
            var before = state.Missions.Select(r => (r.Progress, r.Claimed)).ToArray();
            RefreshBladeSongProgress(state, s.Selected, dungeon: dungeon, raid: raid, cast: cast);
            if (before.SequenceEqual(state.Missions.Select(r => (r.Progress, r.Claimed)))) return;
            if (!_store.SaveBladeSong(state)) continue;
            await SendBladeSongInfoAsync(stream, s, state);
            return;
        }
        _log.Write($"season blade progress conflict char={s.Selected.Id} dungeon={dungeon} raid={raid}");
    }

    private async Task<bool> CommitSeasonAsync(Stream stream, GameSession s, CharStore.SeasonState state,
        List<(int Slot, long ItemId, long Count)> inventory = null)
    {
        var before = s.Selected;
        var next = _store.SettleSeason(before, state, inventory);
        if (next == null) { _log.Write($"season conflict char={before.Id} revision={state.Revision}"); return false; }
        ApplyTicketRow(s, next);
        if (before.StateJson != next.StateJson) await SendCraftChangesAsync(stream, s, before);
        return true;
    }

    private async Task PublishSeasonAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s)) return;
        bool tree = Activities.Active(4182);
        var state = _store.GetSeason(s.Account);
        var now = DateTimeOffset.UtcNow;
        state.Reset(now);
        bool fest = Festival.Login(Activities,s.Selected,state,IsBladeSongChar(s.Selected));
        if (!fest && !CharStore.NeedsFestivalSort(s.Selected) && !state.Undelivered.ContainsKey(s.Selected.Id) &&
            (!tree || state.Counts.ContainsKey("d/login"))) return;
        if (tree) state.Login();
        await CommitSeasonAsync(stream, s, state);
    }

    private async Task SeasonRaidAsync(GameSession s)
    {
        if (s.SpecialRunKind is 8 or 10)
        {
            await SeriesFactAsync(s.Stream,s,"raid",s.SpecialRunKind==10 ? 6u : 7u);
            await BladeFactAsync(s.Stream, s, raid: s.SpecialRunKind == 10 ? 6 : 7);
            await GrowthBoosterFactAsync(s.Stream, s, raid: s.SpecialRunKind == 10 ? 6 : 7);
        }
        if(Blade2021.Enabled && s.SpecialRunKind==9)await BladeFactAsync(s.Stream,s,raid:9);
        bool tree = Activities.Active(4182), explore = Activities.Active(Festival.Explore);
        bool tiger=Activities.Active(Festival.Tiger);
        if (!tree && !explore && !tiger) return;
        var st = _store.GetSeason(s.Account); st.Reset(DateTimeOffset.UtcNow);
        if (!st.Take("w/raid", 2)) return;
        if(tiger)Festival.Bump(st,"fest/tiger-raid");
        if(tree)st.Advance(10);
        if(explore)Festival.Milestone(st,"raid",s.SpecialRunKind==10?20:15,20);
        if(explore && st.Counts["w/raid"]==2)Festival.ExploreTask(st,"w","raid",20,70);
        await CommitSeasonAsync(s.Stream, s, st);
    }

    private byte[] WatcherInfo(GameSession s)
    {
        int gauge = s.Selected == null || s.Selected.AccountId != s.Account ? 0 :
            _store.GetSeason(s.Account).WatcherGauge.GetValueOrDefault(s.Selected.Id);
        return BitConverter.GetBytes(Math.Clamp(gauge, 0, 300000));
    }

    // 成长加速作战/成长资源地下城 400002101-104：通关按预览列表随机掉落（GrowthDungeonRewards）。
    private static bool IsGrowthDungeon(uint id) => id is >= 400002101 and <= 400002104;

    private bool SeasonEntryAllowed(GameSession s, SeasonCatalog.Dungeon d)
    {
        if (!CurrentPlayer(s) || s.Account != s.Selected.AccountId || s.Selected.Level < d.Min ||
           s.SpecialRunKind != 0 || _parties.Members(s.PartyId).Count > 1 || CharStore.GetFatigue(s.Selected) < DungeonFatigue.Minimum(d.Id)) return false;
        if (IsGrowthDungeon(d.Id))
        {
            // 成长加速作战(368)开放时任意角色持成长数据卡可进；刃影之歌(2107)开放时刃影活动角色仍可进。
            bool byGrowth = Activities.Active(GrowthBoosterCatalog.ActivityId);
            bool byBlade = Activities.Active(BladeSongCatalog.ActivityId) && IsBladeSongChar(s.Selected) && _store.GetBladeSong(s.Account).CharId == s.Selected.Id;
            if (!byGrowth && !byBlade)
            {
                _log.Write($"DIAG growth-entry-denied char={s.Selected?.Id} dungeon={d.Id} growth={byGrowth} blade={byBlade}");
                return false;
            }
        }
        else
        {
            if (d.Activity != 0 && !Activities.Active(d.Activity)) return false;
            if (d.Activity == 2107 && (!IsBladeSongChar(s.Selected) || _store.GetBladeSong(s.Account).CharId != s.Selected.Id)) return false;
        }
        if (Festival.IsOther(d.Id) && (CharStore.GetGrowType(s.Selected)>>4)<2) return false;
        if (d.Id == 100000286 && !s.AcceptedQuests.Contains(d.Maze == 0 ? 12213u : 12214u)) return false;
        if (d.Id == 100000287 && !s.AcceptedQuests.Contains(12216u)) return false;
        if (d.Id == SeasonCatalog.Destiny && !CharStore.GetCompletedQuests(s.Selected).Contains(8884u)) return false;
        if (d.Activity == 4188 || d.Floor > 1)
        {
            var st = _store.GetSeason(s.Account); st.Reset(DateTimeOffset.UtcNow);
            if (d.Activity == 4188 && d.Id > 500000002u + st.ForestStage) return false;
            if (d.Floor > 1 && !st.Counts.ContainsKey($"w/court/{s.Selected.Id}/{d.Floor - 1}")) return false;
        }
        return true;
    }

    private static ulong JewelExperience(GameSession s, ulong amount) =>
        s.JewelExpUntil > DateTimeOffset.UtcNow.ToUnixTimeSeconds() && s.Selected?.Level < 100
            ? (uint)Math.Min(uint.MaxValue, amount * 2UL) : amount;

    private async Task<bool> PrepareSeasonAsync(Stream stream, GameSession s, uint id)
    {
        s.Season = null;
        s.JewelExpUntil = 0;
        if (s.Selected?.Level < 100 && Activities.Active(4181) && s.Selected.AccountId == s.Account)
        {
            var state = _store.GetSeason(s.Account);
            if (state.RingOwner == s.Selected.Id && state.HasOpal)
                s.JewelExpUntil = state.RingUses > 0 ? long.MaxValue : state.RingUntil;
        }
        bool ok = true;
        if (BladeSongDungeons.Find(id) is { } layout)
        {
            // Scenario maps also belong to the regular class story. Only the
            // 150 event instances require a designated character.
            ok = CurrentPlayer(s) && IsBladeSongChar(s.Selected) && s.Selected.Level >= layout.MinLevel &&
               (layout.NoFatigue || CharStore.GetFatigue(s.Selected) > 0) &&
               _parties.Members(s.PartyId).Count <= layout.LimitParty &&
               (layout.Kind != "activity" || (BladeSongOpen() && _store.GetBladeSong(s.Account).CharId == s.Selected.Id));
        }
        if (SeasonCatalog.Find(id, id == 100002511 ? SeasonCatalog.WatcherMaze(Random.Shared.Next(1000000)) : id == 100000286 && s.AcceptedQuests.Contains(12214u) ? 1 : 0) is { } d)
        {
            ok = SeasonEntryAllowed(s, d);
            if(ok && Festival.IsRoad(id))
            {
                var paid = _store.EnterRoad(s.Selected,id);
                ok=paid!=null;
                if(ok)ApplyTicketRow(s,paid);
            }
            if (ok && d.Activity == 2107)
            {
                var charged = _store.ChargeGrowthCard(s.Selected);
                ok = charged != null;
                if (ok) ApplyTicketRow(s, charged);
                else if (IsGrowthDungeon(id))
                {
                    _log.Write($"DIAG growth-card-rejected char={s.Selected?.Id} dungeon={id}");
                    s.DungeonId = 0; s.DungeonDifficulty = 0;
                    await SendAsync(stream, s, 1, 16, Packets.Fail(20), "growth-card-rejected16");
                    await SendAsync(stream, s, 0, 488, CrystalNotice488("入场材料不足：需要1个成长数据卡。"), "growth-card-rejected488");
                    return false;
                }
            }
            int effect = 0;
            bool prionBoosted = false;
            if (ok && id is 100002511 or 100002512)
            {
                var paid = _store.ChargeGuide(s.Selected, id, Activities.Active(4181), true, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out effect, out _, out prionBoosted);
                ok = paid != null;
                if (ok) ApplyTicketRow(s, paid);
            }
            if (ok) {
                long prionNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                bool prionPerfect = prionBoosted && CharStore.PrionPotionPerfect(s.Selected, prionNow);
                s.Season = new SeasonRun(d, effect, prionBoosted, prionPerfect);
                s.GrowthClearRewards = null;
                if (prionBoosted) _log.Write($"DIAG prion-potion-entry char={s.Selected?.Id} dungeon={d.Id} perfect={prionPerfect} remaining={CharStore.PrionPotionRemaining(s.Selected, prionNow)}");
                if(d.Id==SeasonCatalog.Destiny){
                    if(s.DestinyEntry is {} entry && entry.Character==s.Selected.Id && entry.Until>=DateTimeOffset.UtcNow)
                        s.Season.Presets=entry.Presets;
                    s.Season.Owner=s.Selected.Id;
                    s.Season.SinScore=DestinyRules.Sins(_store.GetSeason(s.Account));
                }
                s.DestinyEntry=null;
            }
        }
        if (!ok)
        {
            _log.Write($"DIAG season-entry-denied char={s.Selected?.Id} dungeon={id} level={s.Selected?.Level} phase={s.Phase} fatigue={(s.Selected==null?0:CharStore.GetFatigue(s.Selected))}");
            await SendAsync(stream, s, 1, 16, Packets.Fail(20), "season-entry-rejected16");
        }
        return ok;
    }

    private async Task<bool> SeasonMoveAsync(Stream stream, GameSession s, byte[] body)
    {
        if (s.Season is not { } run || run.Dungeon.Id != s.DungeonId) return false;
        var next = body.Length >= 2 ? run.Dungeon.Move(run.Current, body[0], body[1]) : null;
        if (next == null || s.Phase != "Dungeon" || s.SettlementStarted || s.PlayerDead ||
           run.Expired(DateTimeOffset.UtcNow) || !RoomClearedFor(s) || !s.LoadedStoryRooms.Contains(s.MapId))
        {
            _log.Write($"DIAG season-move-denied char={s.Selected?.Id} dungeon={s.DungeonId} maze={run.Dungeon.Maze} map={s.MapId} target={Convert.ToHexString(body.AsSpan(0,Math.Min(2,body.Length)))} adjacent={next!=null} loaded={s.LoadedStoryRooms.Contains(s.MapId)} clear={RoomClearedFor(s)} dead={s.PlayerDead} settlement={s.SettlementStarted}");
            await SendAsync(stream, s, 1, 45, Packets.Fail(20), "season-move-rejected45");
            return true;
        }
        run.Enter(next);
        s.Room = Array.IndexOf(run.Dungeon.Rooms, next);
        s.MapId = next.Id;
        s.RoomKills.Clear();
        await SendAsync(stream, s, 1, 45, new byte[] { 1 }, "season-move45");
        await SendAsync(stream, s, 0, 29, StartMapFor(s, next.Id, null), "season-room29");
        return true;
    }

    private async Task SeasonLoadedAsync(Stream stream, GameSession s)
    {
        if (s.Season is not { } run || run.Dungeon.Id != s.DungeonId || s.SettlementStarted || s.PlayerDead) return;
        if (run.Started == default) run.Started = DateTimeOffset.UtcNow;
        if (run.Dungeon.Activity == 4188 && s.MapId == run.Dungeon.Boss && !run.Expired(DateTimeOffset.UtcNow))
        {
            s.SettlementStarted = true;
            await SendAsync(stream, s, 0, 31, new byte[1], "forest-finish31");
        }
    }

    private async Task SeasonQuestClearAsync(Stream stream, GameSession s)
    {
        uint quest = SeasonCatalog.ClearQuest(s.DungeonId, s.MapId);
        if (s.DungeonId==100002511 && s.Season?.Dungeon.Id==100002511 && s.MapId==s.Season.Dungeon.Boss)
            quest=12483;
        if (quest == 0 || !s.AcceptedQuests.Contains(quest) || CharStore.WisdomReady(s.Selected, quest)) return;
        var saved = _store.SetWisdomReady(s.Selected, quest, true);
        if (saved == null) return;
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(s.AcceptedQuests, s.Selected), "season-ready561");
    }

    private async Task<bool> SeasonClearAsync(Stream stream, GameSession s)
    {
        var d = s.Season?.Dungeon;
        bool tree = Activities.Active(4182);
        bool proper = Packets.SeasonRecommended(s.Selected, s.DungeonId);
        if (d != null && (d.Id != s.DungeonId || (d.Id == SeasonCatalog.Destiny ? s.Season.Phase != 5 : d.Boss != s.MapId))) return false;
        await SeasonQuestClearAsync(stream, s);
        bool weekly=s.SpecialRunKind is 6 or 7 or 11 || s.DungeonId is 9650 or 9651 or 100000285;
        if (d != null || proper || weekly || s.DungeonId is >=400001401 and <=400001550 || Festival.IsDaily(s.DungeonId) && (Activities.Active(Festival.Dawn)||Activities.Active(Festival.Explore)))
        {
            var state = _store.GetSeason(s.Account); state.Reset(DateTimeOffset.UtcNow);
            Festival.Cleared(Activities,s.Selected,state,s.DungeonId,proper,s.DungeonDifficulty);
            if(weekly && Activities.Active(Festival.Explore)){
                Festival.Milestone(state,"weekly",1,1);
                if(Festival.Bump(state,"w/fest/weekly")==2)Festival.ExploreTask(state,"w","weekly",20,70);
            }
            if(proper && Activities.Active(Festival.Explore))
            {
                Festival.Milestone(state,"kills",s.KilledByMap.Values.Sum(x=>x.Count),500);
                int fixedCost=DungeonFatigue.Cost(s.DungeonId);
                if(fixedCost>0 && s.ProductionFatiguePaid)Festival.Milestone(state,"fatigue",fixedCost,156);
            }
            if (proper && state.Take("d/mileage",50))state.Mileage++;
            if (proper && tree) { state.Advance(0); state.Advance(9); }
            if (proper && Activities.Active(4181) && state.Take("d/gems", 3)) state.Grant(490025757);
            if (d?.Activity == 4188) state.ForestClear((int)d.Id - 500000002, tree);
            if (d != null && d.Activity == 2107)
            {
                // 成长加速作战/成长资源活动地下城：按地图奖励表逐项发放（金光细沙为通用保底）。
                if (IsGrowthDungeon(d.Id))
                {
                    var rolled = GrowthDungeonRewards.Roll(d.Id);
                    s.GrowthClearRewards = rolled;
                    foreach (var (reward, count) in rolled) state.Grant((int)reward, (int)count);
                    _log.Write($"DIAG growth-clear-rewards char={s.Selected?.Id} dungeon={d.Id} drops=[{string.Join(",", rolled.Select(x => x.Item + "x" + x.Count))}]");
                }
                else state.Grant(490025851);
            }
            if (d?.Id == 100002511)
            {
                // watcher gauge earning value, V34 thewatcherofcrack.etc
                int light = 0;
                foreach (var room in d.Rooms)
                    if (s.KilledByMap.TryGetValue(room.Id, out var dead))
                        for (int i = 0; i < room.Enemies.Length; i++)
                            if (dead.Contains((uint)(402 + i)))
                                light += room.Enemies[i][0] switch
                                {
                                    109013264 => 1500,
                                    109013270 => 500,
                                    109013255 or 109013254 => 175,
                                    109013263 => 10000,
                                    109013273 => 1000,
                                    109013256 or 109013257 => 417,
                                    _ => 0
                                };
                state.WatcherGauge[s.Selected.Id] = Math.Min(300000, state.WatcherGauge.GetValueOrDefault(s.Selected.Id) + light);
            }
            if (d?.Activity == 2552)
            {
                if (d.Id is 9650 or 100000285) state.Grant(10315595);
                if (d.Id == 9651) state.Grant(10315739);
                if (d.Floor > 0) state.CourtClear(s.Selected.Id, d.Floor, DateTimeOffset.UtcNow);
            }
            if (d?.Id == SeasonCatalog.Destiny)
            {
                if (state.Take("all/destiny-book")) state.Grant(490023497);
                if (s.Season.SinScore>=60000 && state.Take("all/destiny-aura")) state.Grant(490023517);
            }
            if (!await CommitSeasonAsync(stream, s, state)) return false;
        }
        if(proper && !s.PlayerDead && _store.AdvanceEquippedPet(s.Selected) is {} petRow){
            ApplyTicketRow(s,petRow);
            await SendPetsAsync(stream,s);
        }
        await PublishPanelsAsync(stream,s);
        await BladeFactAsync(stream, s, dungeon: s.DungeonId);
        await GrowthBoosterFactAsync(stream, s, dungeon: s.DungeonId);
        return true;
    }

    private async Task DestinyAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if(op==1920 && body.Length==0 && s.Phase=="Town"){
            var d=SeasonCatalog.Find(SeasonCatalog.Destiny,0);
            if(s.Town!=135 || d==null || !SeasonEntryAllowed(s,d)){
                await SendAsync(stream,s,1,op,Packets.Fail(20),"destiny-entry-rejected");return;
            }
            var ack=new byte[15];ack[0]=1;
            BitConverter.TryWriteBytes(ack.AsSpan(1),Random.Shared.Next(1,int.MaxValue));
            var presets=new byte[5];
            for(byte p=0;p<5;p++){
                ack[5+p*2]=p;
                ack[6+p*2]=presets[p]=(byte)Random.Shared.Next(5);
            }
            s.DestinyEntry=(s.Selected.Id,DateTimeOffset.UtcNow.AddMinutes(2),presets);
            await SendAsync(stream,s,1,op,ack,"destiny-entry1920");return;
        }
        var run = s.Season;
        bool ok = run?.Dungeon.Id == SeasonCatalog.Destiny && !run.ResultsShown && s.DungeonId==SeasonCatalog.Destiny && CurrentPlayer(s) && !s.PlayerDead &&
            s.Phase == "Dungeon" && !s.SettlementStarted && Activities.Active(4171);
        int index = body.Length switch { 1 => body[0], 4 => BitConverter.ToInt32(body), _ => -1 };
        int previous = run?.Phase ?? 0;
        bool native=op==1921 && body.Length==19;
        int priorNode=run?.Node??0,priorPoints=run?.Points??0;
        if(native) {
            // V34 reports a locally resolved room. Ignore client totals and replay only valid edges.
            index=body[14];
            ok=ok && run.ReportNode(body[13],index);
        }
        else if (op == 1920) ok = ok && run.Presets==null && run.Select(index);
        else ok = ok && run.Presets==null && (body.Length == 0 || index == run.Node) && run.FinishNode(s.KilledByMap.GetValueOrDefault(s.MapId));
        // Settle each completed phase immediately, including runs abandoned before phase five.
        if (ok && run.Phase > previous)
        {
            var state = _store.GetSeason(s.Account);
            state.Reset(DateTimeOffset.UtcNow);
            int available=130000-DestinyRules.Earned(state);
            int credit=Math.Max(0,Math.Min(available,run.Points));
            state.AngelPoints += credit;
            bool chest=state.Take("d/destiny/" + run.Phase);
            if (chest) state.Grant(490023498 + run.Phase);
            if (await CommitSeasonAsync(stream, s, state))
            {
                run.PaidPoints+=credit;
                if (chest) run.PaidChests|=1<<(run.Phase-1);
                run.Points=0;
            }
            else
            {
                run.Phase = previous;
                run.Node = priorNode;
                run.InNode = !native;
                run.Points = priorPoints;
                ok = false;
            }
        }
        _log.Write($"season destiny char={s.Selected?.Id} op={op} bytes={body.Length} index={index} phase={run?.Phase} node={run?.Node} ok={ok}");
        await SendAsync(stream, s, 1, op, ok ? new byte[] { 1 } : Packets.Fail(20), "destiny-action");
        if (!ok) return;
        if(run.Phase>previous)await SendAsync(stream,s,0,2055,Packets.DestinyState(_store.GetSeason(s.Account)),"destiny-points2055");
        if (op == 1920)
        {
            s.MapId = run.Current.Id; s.RoomKills.Clear();
            await SendAsync(stream, s, 0, 29, StartMapFor(s, s.MapId, null), "destiny-node29");
        }
        else if (run.Phase == 5)
        {
            s.SettlementStarted = true;
            await SendAsync(stream, s, 0, 31, new byte[1], "destiny-finish31");
        }
    }
}
