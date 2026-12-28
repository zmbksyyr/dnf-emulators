using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// BladeSong uses native event851: SongOfBladeEventHudUI A1D8BD and
// info2085 callback58F8F3 both resolve EventMgr851. GM/storage key2107
// remains stable; it is the PVF control-panel name, not the native event ID.
// The creation state1588/1589 shares the level-up event machinery.
public sealed partial class GameServer
{
    private const ushort BladeSongActivityId = BladeSongCatalog.ActivityId;
    // 女鬼剑 job：QuestCatalog/PastQuests 的 Jobs 表下标 11 = "at swordman"
    //（CharStore.Level100Gear.cs 注释确认 Job 是该表下标）。
    private const int BladeSongJob = 11;
    // 刃影 grow 分支：任务 12443-12446 目录 Grow=5，PVF vendetta 任务
    // 原文 `[at swordman] 5`。grow_type 低 4 位是分支、高 4 位是觉醒阶。
    private const int BladeSongBranch = 5;

    // 领奖串行化：同一进程内并发领奖排队，配合已领标记和邮件标题去重
    // 做到幂等（见 HandleBladeSongRewardAsync）。
    private readonly SemaphoreSlim _bladeSongClaimGate = new(1, 1);

    private bool BladeSongOpen() => Activities.Active(BladeSongActivityId);

    private static bool IsBladeSongChar(CharRow row)
        => row != null && row.Job == BladeSongJob
            && (CharStore.GetGrowType(row) & 15) == BladeSongBranch;

    private static bool CanRegisterBlade(CharRow target, int candidateId, int boundId)
    {
        if (!IsBladeSongChar(target)) return false;
        if (boundId != 0) return target.Id == boundId;
        return target.Level == 100 || (target.Level == 1 && candidateId == target.Id);
    }

    // ---- noti1588 选角（9B）----
    // U8 首奖已发 + U8 已指定 + U32 角色下标（未参加 0xFFFFFFFF）
    // + U16 指定时初始等级 + U8 0。
    // 活动关着时发旧的未参加空包（与改动前一致，不惊动客户端）；
    // 开着时填真实状态，下标按 CharId 在当前名单里重算。
    private byte[] BladeSongRosterBody(GameSession s)
    {
        var body = new byte[9];
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(body, 2);
        if (string.IsNullOrEmpty(s.Account) || !BladeSongOpen())
        {
            _log.Write($"DIAG blade-song roster1588 account={s.Account ?? "-"} open={BladeSongOpen()} state=hidden");
            return body;
        }
        var state = _store.GetBladeSong(s.Account);
        int index = state.CharId == 0 ? -1 : s.Roster.FindIndex(c => c.Id == state.CharId);
        body[0] = 1; // No Growth Booster first-login item on the Blade Song channel.
        if (index >= 0)
        {
            body[1] = 1;
            BitConverter.GetBytes((uint)index).CopyTo(body, 2);
            BitConverter.GetBytes((ushort)state.InitialLevel).CopyTo(body, 6);
        }
        _log.Write($"DIAG blade-song roster1588 account={s.Account} open=True events=368,851 char={state.CharId} index={index} initialLevel={state.InitialLevel} firstReward={state.FirstRewardSent}");
        return body;
    }

    // ---- noti1589 进城（43B）+ noti2085 任务（808B）成对发 ----
    // 1589：U8 当前角色是否参加 + U16 已领等级奖励等级（不参加=0）
    // V34 callback 12accc0. Keep both variable sections empty on the town path.
    // Window 0x29F reads +448 and +450 through 7C3DA0 and 12ADD60.
    public static byte[] BladeInfo1589(bool participating, int claimed, bool hideGuide,
        int value=0, IReadOnlyDictionary<ushort,int>? records=null, int? chapters=null,int started=0)
    {
        int count=records?.Count??0;
        if(count>255)throw new ArgumentOutOfRangeException(nameof(records));
        using var buffer=new MemoryStream(43+6*count);
        using var w=new BinaryWriter(buffer);
        w.Write(participating);
        w.Write((ushort)(participating?Math.Clamp(claimed,0,100):0));
        w.Write((byte)0); // no five-byte records
        w.Write((byte)1); // suppress automatic popup 0x84e
        w.Write(value);
        w.Write((byte)count);
        if(records!=null)foreach(var pair in records){w.Write(pair.Key);w.Write(pair.Value);}
        w.Write(hideGuide);
        for(int i=0;i<16;i++){
            int mask=chapters.GetValueOrDefault();
            int prior=(1<<i)-1;
            byte status=!participating || !chapters.HasValue ? (byte)0 :
                (mask&(1<<i))!=0 ? (byte)2 : started==i+1 && (mask&prior)==prior ? (byte)1 : (byte)0;
            w.Write(status);
            w.Write((byte)(status==2?1:0));
        }
        return buffer.ToArray();
    }

    private async Task SendBladeSongInfoAsync(Stream stream, GameSession s, CharStore.BladeSongState state, bool refreshRoad=false)
    {
        bool participating = s.Selected != null && state.CharId != 0 && s.Selected.Id == state.CharId;
        bool road=participating && Blade2021.Enabled && s.Selected.Level>=100
            && (refreshRoad || s.Phase=="Town");
        var info=BladeInfo1589(participating,state.ClaimedLevelReward,state.GuidePreference,
            road?state.Journal.Points:0,road?Blade2021.RoadCounts(s.Selected):null,road?state.Journal.Experiences:null,road?state.Journal.ExperienceStarted:0);
        await SendAsync(stream, s, 0, 1589, info, "blade-song-info1589");
#if BLADE_OFFLINE_TRACE
        if(road)Console.WriteLine("REPLAY1589 "+Convert.ToHexString(info));
#endif

        var missions = new byte[808];
        if (participating)
        {
            if(Blade2021.Enabled) Blade2021.Packet(missions,state,s.Selected);
            else foreach (var row in state.Missions)
            {
                int at = 8 + row.Id * 8;
                BitConverter.GetBytes((uint)Math.Max(0, row.Progress)).CopyTo(missions, at);
                missions[at + 4] = (byte)(row.Claimed ? 1 : 0);
            }
        }
        await SendAsync(stream, s, 0, 2085, missions, "blade-song-missions2085");
        if(participating && Blade2021.Enabled && Activities.Active(Festival.Tiger) && s.Phase=="Town"){
            var stampState=_store.GetSeason(s.Account);
            stampState.Reset(DateTimeOffset.UtcNow);
            Festival.SyncTigerBlade(stampState,state.Journal);
            await SendAsync(stream,s,0,2152,Packets.TigerPanel(stampState),"blade-tiger2152");
        }
        _log.Write($"DIAG blade-song publish1589-2085 account={s.Account} char={s.Selected?.Id} participating={participating} first={info[4] == 0} claimedLevel={(participating ? state.ClaimedLevelReward : 0)} guide={state.GuidePreference}");
    }

    // 进城发布（TownBurstAsync 末尾调用，仿 PublishBattlePassAsync 的门控：
    // 活动关着或不是当前在线角色就不发新包）。
    private async Task PublishBladeSongAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || PrimaryLevelupActivity(s) != LevelupActivity.BladeSong) return;
        var state = _store.GetBladeSong(s.Account);
        if (!IsBladeSongChar(s.Selected) || state.CharId == 0 || s.Selected.Id != state.CharId)
         {
             await SendAsync(stream,s,0,1589,BladeInfo1589(false,0,true),"blade-nonparticipant1589");
             return;
         }
         if (!BladeSongRestrictions.IsBladeSongChar(s.Selected) && _store.MarkBladeSongChar(s.Selected) is {} marked)
            ApplyTicketRow(s,marked);
        RefreshBladeSongProgress(state, s.Selected);
        if(Blade2021.Enabled) await JournalChapters(stream,s,state);
        if (state.InfoFirstPending)
        {
            // 首次标志在本次下发里用掉（字节 4=0），发完清掉并存。
            await SendBladeSongInfoAsync(stream, s, state);
            state.InfoFirstPending = false;
            if (!_store.SaveBladeSong(state))
                _log.Write($"DIAG blade-song publish-save-failed account={s.Account} char={s.Selected.Id}");
            return;
        }
        _store.SaveBladeSong(state);
        await SendBladeSongInfoAsync(stream, s, state);
    }

    internal static void RefreshBladeSongProgress(CharStore.BladeSongState state, CharRow row,
        DateTimeOffset? clock=null, uint dungeon=0, int raid=0, int cast=0)
    {
        if (row==null || row.Id!=state.CharId || row.AccountId!=state.AccountId || !IsBladeSongChar(row)) return;
        if(Blade2021.Enabled){UpdateJournal(state,row,dungeon,raid,clock);return;}
        var now=clock??DateTimeOffset.UtcNow;
        var day=CharStore.FatigueDay(now);
        var week=CharStore.DungeonCountsWeek(now);
        int stage=CharStore.GetGrowType(row)>>4;
        var completed=CharStore.GetCompletedQuests(row).ToHashSet();
        foreach (var mission in BladeSongCatalog.Missions)
        {
            var stored=state.Mission(mission.Id);
            if ((mission.ResetType==1 && state.Day.Length!=0 && state.Day!=day) ||
                (mission.ResetType==2 && state.Week.Length!=0 && state.Week!=week))
            {
                stored.Claimed=false;
                stored.Progress=0;
            }
            int derived=mission.Type switch
            {
                "daily login" => 1,
                "character levelup" => row.Level,
                "character awakening" when stage>=mission.Conditions[0] => 1,
                "clear quest" when mission.Conditions.Any(c=>completed.Contains((uint)c)) => 1,
                "equip item" when CharStore.GetEquipment(row).Any(i=>i.EquipSlot==mission.Conditions[0] && i.ItemId>0) => 1,
                "set switching skill" when CharStore.ProjectSkillSwitch(row).Skill==281 => 1,
                "use awakening skill" when stage>=mission.Conditions[0] && cast==(mission.Conditions[0]==2?297:300) => 1,
                "dungeon clear" when dungeon!=0 && mission.Conditions.Contains((int)dungeon) => stored.Progress+1,
                "clear proper dungeon" when Packets.SeasonRecommended(row,dungeon) => stored.Progress+1,
                "clear raid" when raid!=0 && mission.Conditions.Contains(raid) => stored.Progress+1,
                _ => stored.Progress,
            };
            stored.Progress=Math.Clamp(Math.Max(stored.Progress,derived),0,mission.Target);
        }
        state.Day=day;
        state.Week=week;
        // clear mission 聚合在子任务进度更新后再算一遍（聚合套聚合时
        // 目录里没有这种嵌套，一遍够；只增不减所以重复调用安全）。
        foreach (var mission in BladeSongCatalog.Missions.Where(m => m.Type == "clear mission"))
        {
            var stored = state.Mission(mission.Id);
            int derived = mission.Conditions.Count(id =>
            {
                var sub = BladeSongCatalog.MissionById(id);
                return sub != null && state.Mission(id).Progress >= sub.Target;
            });
            if (derived > stored.Progress) stored.Progress = derived;
        }
    }

    private async Task SendBladeRoadArrivalAsync(Stream stream, GameSession s)
    {
        var state=_store.GetBladeSong(s.Account);
        if(state.CharId!=s.Selected.Id || state.GuidePreference || s.Selected.Level!=100)return;
        var j=state.Journal;
        var info=BladeInfo1589(true,state.ClaimedLevelReward,false,j.Points,Blade2021.RoadCounts(s.Selected),j.Experiences,j.ExperienceStarted);
        await SendAsync(stream,s,0,1589,info,"blade-guide-arrival1589");
    }

    // ---- cmd680/681 应答 ----
    // 成功 45B：U8 1 + U32 活动号 + U32（偏好动作=1 否则 0）
    // + U32 偏好值 + 32B 0。
    // 失败：U8 0 + U16 19 + U32 活动号；cmd681 共 47B（再加 40B 0），
    // cmd680 共 7B。
    private async Task SendBladeSongReplyAsync(Stream stream, GameSession s, ushort op, bool ok,
        bool preferenceAction = false, uint preferenceValue = 0, uint eventId = 851)
    {
        byte[] body;
        if (ok)
        {
            body = new byte[45];
            body[0] = 1;
            BitConverter.GetBytes(eventId).CopyTo(body, 1);
            BitConverter.GetBytes(preferenceAction ? 1u : 0u).CopyTo(body, 5);
            BitConverter.GetBytes(preferenceValue).CopyTo(body, 9);
        }
        else
        {
            body = new byte[op == 681 ? 47 : 7];
            body[0] = 0;
            BitConverter.GetBytes((ushort)19).CopyTo(body, 1);
            BitConverter.GetBytes(eventId).CopyTo(body, 3);
        }
        await SendAsync(stream, s, 1, op, body, ok ? $"blade-song-reply{op}" : $"blade-song-reject{op}");
    }

    private static uint[] BladeSongFields(byte[] body)
    {
        var fields = new uint[body.Length / 4];
        for (int i = 0; i < fields.Length; i++) fields[i] = BitConverter.ToUInt32(body, i * 4);
        return fields;
    }

    private bool CanSwitchBladeRoom(GameSession s) =>
        s.Phase=="Town" && s.PartyId==0 && s.DisassemblyShop==null && s.VisitingMachine==null
        && (s.Town,s.Area) is (38,1) or (132,1) or (133,0) or (133,1)
        && BladeTownGuideEnabled(s) && BladeTraveller(s) && s.Selected.Level==100;

    private async Task SwitchBladeRoomAsync(Stream stream,GameSession s,bool blade)
    {
        s.ChannelEntryAreaPending=false;
        s.Town=blade?132u:38u; s.Area=1; s.X=450; s.Y=blade?255:234; s.Dir=5;
        await SendTownAreaAsync(stream,s);
        _log.Write($"DIAG blade-room char={s.Selected.Id} location={s.Town}/{s.Area}");
    }

    private async Task BladeRoomCommandAsync(Stream stream,GameSession s,bool blade)
    {
        bool ok=CanSwitchBladeRoom(s);
        await SendAsync(stream,s,1,17,ok?GuildClientPackets.Accepted():GuildClientPackets.Rejected(0),"blade-room17");
        if(!ok)
        {
            await SendAsync(stream,s,0,488,CrystalNotice488("请使用满级活动刃影，在普通频道单人进入赛丽亚房间或无名镇后再试。"),"blade-room488");
            return;
        }
        await SwitchBladeRoomAsync(stream,s,blade);
    }

    // ---- cmd681 EVENT_REQUEST ----
    // [368,1,新建角色 ID 或已有角色下标,0] 16B 指定参加角色；[2107,2,0/1] 12B 引导偏好；
    // [2107,0,16] 12B 查询任务（回 1589+2085）。形状按 protocol-evidence
    // §3，活动号字段待实测（见文件头）。
    private async Task HandleBladeSongRequestAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        _log.Write($"DIAG blade-song cmd681 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (f.Length > 0 && f[0] == 609) { await HandleEpicChangeRequestAsync(stream, s, body); return; }
        if (f.Length == 0 || (f[0] != 368 && f[0] != 851 && f[0] != BladeSongActivityId)) return;
        uint replyEvent = f[0] == 368 ? 368u : 851u;
        if (!BladeSongOpen() || !s.Authed || string.IsNullOrEmpty(s.Account))
        {
            await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
            return;
        }

        if (body.Length == 16 && f[1] == 1 && f[3] == 0)
        {
            // 指定参加角色：女鬼剑（job 11）+ 刃影分支（grow 低 4 位 = 5），
            // 每账号 1 个（characgrowth etc [max creation count] 1）。
            // 已指定同一角色重复请求按成功回（幂等）；指定别的角色拒绝。
            if (s.Roster.Count == 0) s.Roster = _store.ListCharacters(s.Account);
            int index = f[2] <= int.MaxValue ? (int)f[2] : -1;
            // V34 echoes the create acknowledgement ID before switching to roster indices.
            if (s.NewBladeCandidateId > 0 && index == s.NewBladeCandidateId)
                index = s.Roster.FindIndex(row => row.Id == s.NewBladeCandidateId);
            var target = index >= 0 && index < s.Roster.Count ? _store.FindCharacter(s.Roster[index].Id) : null;
            var state = _store.GetBladeSong(s.Account);
            bool ok = target != null && target.AccountId==s.Account && CanRegisterBlade(target, s.NewBladeCandidateId, state.CharId);
            if (ok && state.CharId == 0)
            {
                state.CharId = target.Id;
                state.RosterIndex = index;
                state.InitialLevel = target.Level;
                state.RegisteredAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                state.InfoFirstPending = false;
                ok = _store.SaveBladeSong(state);
                if (!ok) state = _store.GetBladeSong(s.Account);
            }
                if (ok)
                {
                    var marked = _store.MarkBladeSongChar(target);
                ok=marked!=null;
                if(ok)s.Roster[index]=marked;
                else _log.Write($"DIAG blade-song mark-failed account={s.Account} char={target.Id}");
            }
            _log.Write($"DIAG blade-song register account={s.Account} index={index} char={target?.Id} job={target?.Job} grow={(target == null ? -1 : CharStore.GetGrowType(target))} existing={state.CharId} ok={ok}");
            if (ok && s.Selected?.Id==state.CharId)
                ApplyTicketRow(s,s.Roster[index]);
            if (ok)
            {
                // 顺序按证据：先发 noti1588 更新，再回 cmd681 应答。
                // 首奖物品原文没查到，不发邮件，FirstRewardSent 保持 false。
                await SendAsync(stream, s, 0, 1588, BladeSongRosterBody(s), "blade-song-register1588");
            }
            await SendBladeSongReplyAsync(stream, s, 681, ok, eventId: replyEvent);
            return;
        }

        // Native experience card 986B50 -> 12AEC20. Accept only the first unfinished
        // task. A click never credits a clear, grants points or runs claim handlers.
        if (body.Length == 16 && f[0] == 368 && f[1] == 3 && f[2] < 16 && f[3] == 1)
        {
            int step=(int)f[2];
            var state=_store.GetBladeSong(s.Account);
            int mask=state.Journal.Experiences;
            bool valid=s.Phase=="Town" && s.Selected is {Level:100} && s.Selected.Id==state.CharId
                && BladeTownGuideEnabled(s) && BladeTraveller(s)
                && (mask & ((2 << step)-1)) == (1 << step)-1;
            // A completed card is navigation only. Preserve the current task and rewards.
            bool revisit=step==0 && (mask&1)!=0 && CanSwitchBladeRoom(s);
            if(valid && state.Journal.ExperienceStarted!=step+1)
            {
                state.Journal.ExperienceStarted=step+1;
                valid=_store.SaveBladeSong(state);
            }
            valid |= revisit;
            await SendBladeSongReplyAsync(stream,s,681,valid,eventId:368);
            if(valid)
            {
                await SendBladeSongInfoAsync(stream,s,state,refreshRoad:true);
                if(step==0 && s.Town!=132 && CanSwitchBladeRoom(s))
                    await SwitchBladeRoomAsync(stream,s,true);
            }
            _log.Write($"DIAG blade-guide681 step={step} accepted={valid} mask={mask} location={s.Town}/{s.Area}");
            return;
        }

        if (body.Length == 12 && f[1] == 2 && f[2] <= 1)
        {
            var state = _store.GetBladeSong(s.Account);
            state.GuidePreference = f[2] == 1;
            bool ok = _store.SaveBladeSong(state);
            _log.Write($"DIAG blade-song preference account={s.Account} value={f[2]} ok={ok}");
            await SendBladeSongReplyAsync(stream, s, 681, ok, preferenceAction: true, preferenceValue: f[2], eventId: replyEvent);
            return;
        }

        if (body.Length == 12 && f[1] == 0 && f[2] == 16)
        {
            var state = _store.GetBladeSong(s.Account);
            if (s.Selected != null && s.Selected.Id == state.CharId && state.CharId != 0)
            {
                RefreshBladeSongProgress(state, s.Selected);
                if(_store.SaveBladeSong(state) && Blade2021.Enabled && s.Phase=="Town")await JournalChapters(stream,s,state);
            }
            await SendBladeSongInfoAsync(stream, s, state, refreshRoad:true);
            await SendBladeSongReplyAsync(stream, s, 681, true, eventId: replyEvent);
            return;
        }

        _log.Write($"DIAG blade-song cmd681-unmatched account={s.Account} len={body.Length} fields=[{string.Join(",", f)}]");
        await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
    }

    // C680 routes level boxes on 368 and mission rows on 851.
    private async Task HandleBladeSongRewardAsync(Stream stream, GameSession s, byte[] body)
    {
        var f=BladeSongFields(body);
        if (f.Length==0 || f[0] is not (368 or 851 or BladeSongActivityId)) return;
        uint channel=f[0]==368 ? 368u : 851u;
        bool road=Blade2021.Enabled && channel==368 && body.Length==12 && f[1]==3 && f[2]<31;
        if (!BladeSongOpen() || (!road && body.Length!=8) || !CurrentPlayer(s) || s.Selected.AccountId!=s.Account)
        {
            await SendBladeSongReplyAsync(stream,s,680,false,eventId:channel);
            return;
        }
        if(road){
            await JournalClaim(stream,s,Blade2021.RoadBase+(int)f[2],true);
            return;
        }
        if (channel==368)
        {
            var state=_store.GetBladeSong(s.Account);
            bool ok=false;
            if (f[1]==1 && (!Blade2021.Enabled || state.InitialLevel==1) && state.CharId==s.Selected.Id && IsBladeSongChar(s.Selected))
            {
                var claimed=BladeSongRestrictions.Parse(s.Selected).Claimed.ToHashSet();
                foreach(var reward in BladeSongShopCatalog.LevelRewards.OrderBy(r=>r.RequiredLevel))
                {
                    // The growth track is exclusive to newly created Blade participants.
                    if (reward.RequiredLevel < state.InitialLevel) continue;
                    if (!reward.Verified || reward.RequiredLevel>s.Selected.Level || reward.RequiredLevel<=state.ClaimedLevelReward) continue;
                    if (!claimed.Contains(reward.ClaimId) &&
                        await TryBladeSongClaimAsync(stream,s,reward.ClaimId,reward.ClaimId)!=CharStore.BladeSongTxResult.Ok) break;
                    state.ClaimedLevelReward=reward.RequiredLevel;
                    ok=true;
                }
                if (ok)
                {
                    state.FirstRewardSent=true;
                    RefreshBladeSongProgress(state,s.Selected);
                    ok=_store.SaveBladeSong(state);
                    if(ok) await SendBladeSongInfoAsync(stream,s,state);
                }
            }
            await SendBladeSongReplyAsync(stream,s,680,ok,eventId:channel);
            return;
        }

        int missionId = f[1] <= int.MaxValue ? (int)f[1] : -1;
        if(Blade2021.Enabled){
            if(Blade2021.IsNode(missionId))await SendBladeSongReplyAsync(stream,s,680,false,eventId:channel);
            else await JournalClaim(stream,s,missionId);
            return;
        }
        var mission = BladeSongCatalog.MissionById(missionId);
        if (mission == null)
        {
            await SendBladeSongReplyAsync(stream, s, 680, false);
            return;
        }

        await _bladeSongClaimGate.WaitAsync();
        try
        {
            var state = _store.GetBladeSong(s.Account);
            bool participating = state.CharId != 0 && s.Selected.Id == state.CharId && IsBladeSongChar(s.Selected);
            if (participating) RefreshBladeSongProgress(state, s.Selected);
            var row = state.Mission(missionId);
            // [enable mission reward] 前置：按前置任务已达标（完成）读，
            // 还是要前置已领才解锁，原文没写，待实测。
            bool prerequisiteOk = mission.EnableMissionReward < 0
                || (BladeSongCatalog.MissionById(mission.EnableMissionReward) is { } pre
                    && state.Mission(pre.Id).Progress >= pre.Target);
            bool ok = participating && !row.Claimed && row.Progress >= mission.Target
                && mission.RewardItem > 0 && mission.RewardCount > 0 && prerequisiteOk;
            _log.Write($"DIAG blade-song claim account={s.Account} char={s.Selected.Id} mission={missionId} participating={participating} progress={row.Progress}/{mission.Target} claimed={row.Claimed} prerequisite={mission.EnableMissionReward}/{prerequisiteOk} item={mission.RewardItem}x{mission.RewardCount} ok={ok}");
            if (!ok)
            {
                if (participating) _store.SaveBladeSong(state);
                await SendBladeSongReplyAsync(stream, s, 680, false);
                return;
            }

            // 领奖走邮件（仿满级邮件先例：AppendAuctionMail + noti99 提醒）。
            // 幂等三层：进程内领奖锁串行化；已领标记；邮件按确定性标题
            // 去重——发信后存标记失败/崩溃时，重复领奖查到同标题邮件就
            // 不再发第二封，只补标记。
            string period=mission.ResetType switch {1=>state.Day,2=>state.Week,_=>""};
            string title = $"刃影之歌任务奖励（任务{missionId}）"+period;
            var auction = await EnsureAuctionStateAsync();
            bool mailExists;
            await _auctionLock.WaitAsync();
            try
            {
                if(!CurrentPlayer(s) || !MailboxAvailable() || state.CharId!=s.Selected.Id)
                {await SendBladeSongReplyAsync(stream,s,680,false);return;}
                mailExists = auction.Mails.Any(m => m.ToCharId == s.Selected.Id && m.ToAccount==s.Account && m.Sender=="刃影之歌" && m.Title == title);
                if (!mailExists)
                {
                    AppendAuctionMail(auction, s.Selected.Id, s.Account, "刃影之歌", title,
                        $"恭喜完成刃影之歌任务「{(string.IsNullOrEmpty(mission.Text) ? missionId.ToString() : mission.Text)}」，奖励已通过邮件发放，请在邮箱领取。",
                        0, 0, new List<(long, long)> { (mission.RewardItem, mission.RewardCount) });
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {await SendBladeSongReplyAsync(stream,s,680,false);return;}
            finally { _auctionLock.Release(); }
            if (mailExists)
                _log.Write($"DIAG blade-song claim-mail-dedup account={s.Account} char={s.Selected.Id} mission={missionId}");

            row.Claimed = true;
            bool saved=_store.SaveBladeSong(state);
            if (!saved)
                _log.Write($"DIAG blade-song claim-mark-failed account={s.Account} char={s.Selected.Id} mission={missionId} mailAlreadySent=True");

            // 顺序按证据：邮件提醒 -> 1589+2085 -> cmd680 应答。
            // （证据里的“邮件列表 noti”在本服没有对应下发包，只有
            // noti99 邮箱提醒，缺口待实测。）
            await AlarmMailboxAsync(s.Selected.Id);
            await SendBladeSongInfoAsync(stream, s, saved ? state : _store.GetBladeSong(s.Account));
            await SendBladeSongReplyAsync(stream, s, 680, saved);
        }
        finally { _bladeSongClaimGate.Release(); }
    }
}
