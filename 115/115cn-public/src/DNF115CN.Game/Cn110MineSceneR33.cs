#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    public Cn110MineBattleR33? MineBattle { get; set; }
    public Handlers.Cn115RedMineRuntime? RedMineNative { get; set; }
    public Cn115BorderlineRuntime? Borderline { get; set; }

    public async Task<bool> OpenMineNativeAsync(GameConnectionState c, CharacterRecord player, int tier, CancellationToken ct)
    {
        var service = MineBattle;
        var owner = c.Session.ReadIdentity();
        if (service == null || tier is < 1 or > 3 || owner.Character != player.Id || owner.Account != player.AccountId ||
            !c.Session.Owns(owner) || c.QuestAdventure != null || c.QuestDungeonMenu || c.PendingTownTeleport.HasValue ||
            (c.QuestTownId ?? player.TownId) != 218u)
        {
            return false;
        }
        try
        {
            int week = service.CurrentWeek(Clock.GetUtcNow());
            int cleared = service.Store.Cleared(player.AccountId, player.Id, week, tier);
            if (cleared >= 4) return false;
            var route = service.Route(tier, cleared, week);
            var profile = service.Profile(route.Dungeon);
            if (player.Level < profile.MinimumLevel) return false;
            profile = RemapActors(c, profile.SelectDifficulty(0), player.Id);
            if (profile == null) return false;
            ct.ThrowIfCancellationRequested();
            if (!c.Session.Owns(owner)) return false;
            var entry = service.Store.Start(player.AccountId, player.Id, week, tier, cleared);
            var run = new QuestAdventureState(profile) { MineRun = new(entry, route.Bag) };
            c.PendingQuestContinuation = null; c.PreviousQuestSettlement = null; c.QuestContinuationRetryRequested = false;
            c.ReturnedQuestCinematic = null; c.PendingNpcRangeCallbacks.Clear(); c.QuestAdventure = run;
            bool Current() => c.Session.Owns(owner) && ReferenceEquals(c.QuestAdventure, run) && !c.Disconnected.IsCancellationRequested;
            if (!Current()) return false;
            await EnterDungeonGateAsync(c, player, ct);
            if (!Current()) return false;
            await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
            if (!Current()) return false;
            await SendDungeonUserStateAsync(c, player.Id, ct);
            if (!Current()) return false;
            await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
            if (!Current()) return false;
            await InstallRoom(c, run, ct);
            if (!Current()) return false;
            await SendDungeonUserStateAsync(c, player.Id, ct);
            return Current();
        }
        catch (Exception ex) when (ex is InvalidDataException or SqliteException or PvfFormatException or KeyNotFoundException
            or ArgumentException or FormatException or InvalidOperationException or OverflowException or IOException)
        {
            _log.Write(ProtocolLogLevel.Warn, "MINE", "Native mine entry refused: " + ex.Message, c.ConnectionId);
            return false;
        }
    }

    public async Task<string> OpenMineR33(GameConnectionState c,CharacterRecord player,int tier,bool start,CancellationToken ct)
    {
        var service=MineBattle;
        var owner=c.Session.ReadIdentity();
        if (service==null || owner.Character!=player.Id || owner.Account!=player.AccountId ||
            !c.Session.Owns(owner) || c.QuestAdventure!=null || c.QuestDungeonMenu || c.PendingTownTeleport.HasValue ||
            SpecialChannelTown?.MineRecruitment(c,player,null)!=true) return "请在赤红铁矿频道的城镇单人进入。";
        try
        {
            int week=service.CurrentWeek(Clock.GetUtcNow());
            int cleared=service.Store.Cleared(player.AccountId,player.Id,week,tier);
            if (cleared==4) return $"铁矿{tier}档本周四关已完成。";
            var route=service.Route(tier,cleared,week);
            if (!start) return $"铁矿{tier}档本周 {cleared}/4，下关副本 {route.Dungeon}。输入 #mine go {tier} 挑战。";
            if (!player.TutorialCompleted) return "请先完成角色序章。";
            var refusal=SpecialChannelTown.AdmissionRefusal(c,player,1);
            if (refusal!=null) return refusal;
            var access=SpecialChannelTown.SpecialAdmission!.CheckMine(Encoding.ASCII.GetBytes($"#mine {tier}"),player,_=>null);
            if (!access.Accepted) return access.Notice;
            var profile=service.Profile(route.Dungeon);
            if (player.Level<profile.MinimumLevel) return $"本关需要等级 {profile.MinimumLevel}。";
            profile=RemapActors(c,profile.SelectDifficulty(0),player.Id);
            if (profile==null) return "战斗对象编号不足，请重新选择角色。";
            ct.ThrowIfCancellationRequested();
            if (!c.Session.Owns(owner)) return "角色已切换。";
            var entry=service.Store.Start(player.AccountId,player.Id,week,tier,cleared);
            var run=new QuestAdventureState(profile) { MineRun=new(entry,route.Bag) };
            c.PendingQuestContinuation=null; c.PreviousQuestSettlement=null; c.QuestContinuationRetryRequested=false;
            c.ReturnedQuestCinematic=null; c.PendingNpcRangeCallbacks.Clear(); c.QuestAdventure=run;
            bool CurrentR680() => c.Session.Owns(owner) && ReferenceEquals(c.QuestAdventure,run) &&
                !c.Disconnected.IsCancellationRequested;
            if (!CurrentR680()) return "角色连接已切换，铁矿场次已保留。";
            await EnterDungeonGateAsync(c,player,ct);
            if (!CurrentR680()) return "角色连接已切换，铁矿场次已保留。";
            await Send(c,0,27,Convert.FromHexString(profile.SelectionHex),ct);
            if (!CurrentR680()) return "角色连接已切换，铁矿场次已保留。";
            await SendDungeonUserStateAsync(c,player.Id,ct);
            if (!CurrentR680()) return "角色连接已切换，铁矿场次已保留。";
            await Send(c,0,28,Convert.FromHexString(profile.InfoHex),ct);
            if (!CurrentR680()) return "角色连接已切换，铁矿场次已保留。";
            await InstallRoom(c,run,ct);
            if (!CurrentR680()) return "角色连接已切换，铁矿场次已保留。";
            await SendDungeonUserStateAsync(c,player.Id,ct);
            if (!CurrentR680()) return "角色连接已切换，铁矿场次已保留。";
            return $"进入赤红铁矿{tier}档第{entry.Stage}关。";
        }
        catch (Exception ex) when (ex is InvalidDataException or SqliteException or PvfFormatException or KeyNotFoundException
            or ArgumentException or FormatException or InvalidOperationException or OverflowException or IOException)
        {
            _log.Write(ProtocolLogLevel.Warn,"MINE","Mine entry refused: "+ex.Message,c.ConnectionId);
            return "铁矿资源、进度或地图暂不可用，请回城重试。";
        }
    }

    private async Task<bool> SettleMineR33(GameConnectionState c,CharacterRecord player,QuestAdventureState run,CancellationToken ct)
    {
        var battle=run.MineRun!;
        if (!run.Loaded || !run.Clear || battle.Entry.Character!=player.Id || battle.Entry.Account!=player.AccountId) return true;
        var ownerR680 = c.Session.ReadIdentity();
        bool CurrentR680() => ownerR680.Account == player.AccountId && ownerR680.Character == player.Id &&
            c.Session.Owns(ownerR680) && ReferenceEquals(c.QuestAdventure,run) &&
            !c.Disconnected.IsCancellationRequested;
        if (!CurrentR680()) return true;
        if (!run.Settled)
        {
            var now=Clock.GetUtcNow();
            try
            {
                var service=MineBattle!;
                if (!service.Store.Complete(battle.Entry,service.CurrentWeek(now),battle.Bag,now.ToUnixTimeSeconds()))
                {
                    await Send(c,0,488,Cn110RaidWave3.Notice("旧场次或已跨周，请回城查看最新矿区进度。"),ct);
                    return true;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or SqliteException)
            {
                await Send(c,0,488,Cn110RaidWave3.Notice("铁矿结算暂未完成，请检查邮箱空间后再结算。"),ct);
                return true;
            }
            run.Settled=true; run.ClearGold=0; c.MailPollAt=0;
            await NotifyCn110ContentCompletionAsync(c,player.AccountId,player.Id,run,"mine",ct);
            if (!CurrentR680()) return true;
            if (RedMineNative != null)
            {
                await RedMineNative.NotifyStageSettledAsync(c, player, battle.Entry.Tier, battle.Entry.Stage, battle.Bag, ct, rewardAlreadyMailed: battle.Entry.Stage == 4);
                if (!CurrentR680()) return true;
            }
        }
        byte[] result=Convert.FromHexString(run.Profile.ResultHex);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9),checked((ushort)player.Id));
        await Send(c,0,34,result,ct);
        if (!CurrentR680()) return true;
        await c.Sink.SendAsync(_progression.BuildExperienceFrame(c,player),"CN115 mine stage result",ct);
        if (!CurrentR680()) return true;
        await Send(c,0,35,DungeonRewardsCn115.Common(Convert.FromHexString(run.Profile.RewardsHex),0u,0u,0u),ct,compressed:true);
        if (!CurrentR680()) return true;
        await Send(c,0,488,Cn110RaidWave3.Notice(battle.Entry.Stage==4 ? $"本档四关已完成，矿区奖励袋 {battle.Bag} 已寄至邮箱。" :
            $"已完成第{battle.Entry.Stage}关。回城输入 #mine go {battle.Entry.Tier} 继续。"),ct);
        if (!CurrentR680()) return true;
        return true;
    }

    internal QuestAdventureProfile? PrepareSharedBorderlineProfile(
        IReadOnlyList<GameConnectionState> connections,
        QuestAdventureProfile source,
        Cn115BorderlineRuntime.ActiveBattle battle)
    {
        if (connections.Count == 0)
        {
            return null;
        }
        long actorBudget = 1;
        foreach (var bm in battle.Members)
        {
            if (bm.Character > actorBudget) actorBudget = bm.Character;
        }
        int sharedStart = 0;
        foreach (GameConnectionState conn in connections)
        {
            if (conn.NextOrdinaryMonster > sharedStart) sharedStart = conn.NextOrdinaryMonster;
        }
        GameConnectionState anchor = connections[0];
        anchor.NextOrdinaryMonster = sharedStart;
        QuestAdventureProfile? mapped = RemapActors(anchor, source.SelectDifficulty(checked((byte)battle.Difficulty)), actorBudget);
        if (mapped == null)
        {
            return null;
        }
        foreach (GameConnectionState conn in connections)
        {
            conn.NextOrdinaryMonster = anchor.NextOrdinaryMonster;
        }
        return mapped;
    }

    internal async Task<bool> OpenBorderlineAsync(
        GameConnectionState c,
        CharacterRecord player,
        QuestAdventureProfile source,
        Cn115BorderlineRuntime.ActiveBattle battle,
        CancellationToken ct,
        QuestAdventureProfile? preMappedProfile = null)
    {
        var owner = c.Session.ReadIdentity();
        if (owner.Character != player.Id || owner.Account != player.AccountId || !c.Session.Owns(owner)
            || c.QuestAdventure != null || c.QuestDungeonMenu || c.PendingTownTeleport.HasValue)
        {
            return false;
        }
        QuestAdventureProfile? profile = preMappedProfile;
        if (profile == null)
        {
            long actorBudget = player.Id;
            foreach (var bm in battle.Members)
            {
                if (bm.Character > actorBudget) actorBudget = bm.Character;
            }
            profile = RemapActors(c, source.SelectDifficulty(checked((byte)battle.Difficulty)), actorBudget);
        }
        if (profile == null)
        {
            return false;
        }
        byte seat = (byte)Math.Max(0, battle.Members.FindIndex(m => m.Character == player.Id));
        var run = new QuestAdventureState(profile)
        {
            RunId = battle.RunId,
            PartySeat = seat,
            BorderlineBattle = battle
        };
        c.PendingQuestContinuation = null;
        c.PreviousQuestSettlement = null;
        c.QuestContinuationRetryRequested = false;
        c.ReturnedQuestCinematic = null;
        c.PendingNpcRangeCallbacks.Clear();
        c.QuestAdventure = run;
        bool Current() => c.Session.Owns(owner) && ReferenceEquals(c.QuestAdventure, run) && !c.Disconnected.IsCancellationRequested;
        if (!Current()) return false;
        await EnterDungeonGateAsync(c, player, ct);
        if (!Current()) return false;
        await Send(c, 0, 27, Convert.FromHexString(profile.SelectionHex), ct);
        if (!Current()) return false;
        await SendDungeonUserStateAsync(c, player.Id, ct);
        if (!Current()) return false;
        await Send(c, 0, 28, Convert.FromHexString(profile.InfoHex), ct);
        if (!Current()) return false;
        await InstallRoom(c, run, ct);
        if (!Current()) return false;
        await SendDungeonUserStateAsync(c, player.Id, ct);
        return Current();
    }

    internal async Task CompleteBorderlineSettlementAsync(GameConnectionState c, CharacterRecord player, QuestAdventureState run, CancellationToken ct)
    {
        var owner = c.Session.ReadIdentity();
        bool Current() => owner.Account == player.AccountId && owner.Character == player.Id
            && c.Session.Owns(owner) && ReferenceEquals(c.QuestAdventure, run)
            && !c.Disconnected.IsCancellationRequested;
        if (!Current()) return;
        byte[] result = Convert.FromHexString(run.Profile.ResultHex);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)player.Id));
        await Send(c, 0, 34, result, ct);
        if (!Current()) return;
        await c.Sink.SendAsync(_progression.BuildExperienceFrame(c, player), "CN115 borderline result", ct);
        if (!Current()) return;
        await Send(c, 0, 35, DungeonRewardsCn115.Common(Convert.FromHexString(run.Profile.RewardsHex), 0u, 0u, 0u), ct, compressed: true);
    }
}
