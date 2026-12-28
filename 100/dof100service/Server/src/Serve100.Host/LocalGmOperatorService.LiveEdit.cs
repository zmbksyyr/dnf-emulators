using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    /// <summary>账号在线时在它自己的会话里改库并换上新数据；账号不在线返回 null，由离线入口处理。</summary>
    internal async Task<LocalGmLiveEditOutcome?> EditLiveAsync(string account,SqliteStateStore store,
        Func<SqliteConnection,SqliteTransaction,object?> apply,Action<SqliteConnection,SqliteTransaction>? local,CancellationToken token,
        Func<SessionSnapshot,string?>? busy=null,ILocalSkillCatalog? premiumSkills=null,IReadOnlySet<string>? topics=null)
    {
        var owner=FindWebOwner(account);
        if(owner is null)return null;
        var result=await SubmitWebAsync(owner,new LocalGmLiveEditCommand(account,
            (current,ct)=>store.PrepareLiveEditAsync(current,apply,local,ct,premiumSkills,topics)){Busy=busy},token);
        var outcome=result.Outcome as LocalGmLiveEditOutcome??throw new InvalidDataException("在线修改未收到处理结果。");
        if(outcome.Error is {} error)ExceptionDispatchInfo.Throw(error);
        return outcome;
    }

    /// <summary>账号在线时重发当前角色的背包仓库；给了任务目录时改发任务。</summary>
    internal async Task<bool> RefreshLiveAsync(string account,ILocalQuestCatalog? quests)
    {
        var owner=FindWebOwner(account);
        if(owner?.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{Gameplay.Initialized:true} character} live
            ||owner.Snapshot.Get<LocalAssetsSnapshot>() is not {} assets)return true;
        return await NotifyCommittedAsync(live,async (context,ct)=>
        {
            if(quests is null){await LocalAssetsModule.ProjectGameplayAsync(context,0,live,assets,ct);return;}
            await ProjectWebQuestsAsync(context,character,assets,quests,ct);
        },CancellationToken.None);
    }

    private static bool InDungeon(RouteContext context)
        =>context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};

    /// <summary>把刚提交的数据推给游戏客户端。topics 是额外要刷新的活动面板。</summary>
    internal async ValueTask<bool> ProjectLiveEditAsync(LocalGmLiveEditOutcome outcome,IReadOnlySet<string> topics,
        ILocalQuestCatalog quests,ILocalFateCatalog? fate,ILocalMiningStore store,LocalMercenaryRules? adventure=null)
    {
        if(outcome.Account.Selected is not {Gameplay.Initialized:true} character||outcome.Assets is not {} assets)return true;
        return await NotifyCommittedAsync(outcome.Account,async (context,ct)=>
        {
            ValueTask Send(ushort op,byte[] body,bool compressed=false)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body,compressed:compressed),ct);
            byte[] Template(ushort op)=>NativeFinishedTemplates.AfterBootstrap.First(p=>p.Opcode==op).Body;
            var time=DateTimeOffset.UtcNow;
            uint now=checked((uint)time.ToUnixTimeSeconds());
            var previous=outcome.Previous?.Selected;
            var premium=outcome.Account.Premium;
            var before=outcome.Previous?.Premium??premium;
            bool diamond=before.BlackDiamondExpiresAt!=premium.BlackDiamondExpiresAt;
            bool skillMaster=before.SkillMasterExpiresAt!=premium.SkillMasterExpiresAt;
            bool privilege=before.Privilege!=premium.Privilege;
            bool crystal=before.CrystalExpiresAt!=premium.CrystalExpiresAt;
            bool growth=previous?.Gameplay.Progression.GrowType!=character.Gameplay.Progression.GrowType;
            bool expert=topics.Contains("expertjob");
            bool actorChanged=outcome.Refreshed||growth||expert;
            if(diamond||skillMaster||crystal||before.GrowthExpiresAt!=premium.GrowthExpiresAt||before.ConquerorExpiresAt!=premium.ConquerorExpiresAt)
                await LocalPremiumModule.ProjectAsync(context,0,time,ct,previous:before);
            if(before.Services!=premium.Services)
                await LocalCharacterServiceModule.ProjectAsync(context,outcome.Account,time,0,ct,force:true);
            if(privilege)await LocalPrivilegeModule.ProjectAsync(context,outcome.Account,time,0,ct);
            if((actorChanged||diamond||privilege)&&!InDungeon(context))
            {
                var actor=LocalEntryModule.View(character);
                await Send(2,LocalActorProjection.Mode0(context,actor));
                if(actorChanged)await Send(2,LocalActorProjection.Mode1(context,actor,true));
            }
            if(diamond)await Send(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
            if(expert&&items!=null)await Send(LocalExpertJobPackets.DetailsOpcode,LocalExpertJobModule.Details(items.ExpertJobs,character));
            if(actorChanged||skillMaster||topics.Contains("skills"))
                await LocalSkillsModule.ProjectAsync(context,0,character,ct,rebuild:growth);
            if(previous?.NativeEquipmentSlotMask!=character.NativeEquipmentSlotMask)
                await LocalQuestsModule.ProjectEquipmentSlotsAsync(context,0,character,ct);
            if(actorChanged)
            {
                await ProjectWebQuestsAsync(context,character,assets,quests,ct);
                foreach(var packet in LocalSpecialAssetsModule.BuildProjection(character,assets,context.PetNames))
                    await Send(packet.Opcode,packet.Body);
            }
            if(outcome.Refreshed||topics.Contains("wallet"))
                await LocalAssetsModule.ProjectGameplayAsync(context,0,outcome.Account,assets,ct);
            if(topics.Contains("medal")&&!assets.Items.Any(row=>row.Location==LocalMedalInventory.Location))
                await Send(13,LocalAssetsModule.MedalPacket(assets));
            if(outcome.Talismans is {} talismans)await Send(13,LocalTalismanModule.Inventory(talismans));
            if(outcome.Weiyang is {} weiyang)await LocalWeiyangModule.ProjectInventoryAsync(context,0,weiyang,true,ct);
            if(crystal)await LocalCrystalContractModule.ProjectAsync(context,0,time,ct);
            if(topics.Contains("mileage"))
            {
                var (earned,daily)=await LocalMileageLedger.ReadAsync(context,assets.Mileage,ct);
                await Send(413,LocalMileagePackets.Login(assets.Mileage,earned,daily));
            }
            if(topics.Contains("fate")&&fate?.Definition is {} definition)
                await Send(2055,LocalFateModule.StatePacket(character.Gameplay.Fate,definition,DateTimeOffset.UtcNow));
            if(topics.Contains("quotas"))
            {
                var war=LocalEvildomWarAdmission.Read(assets,DateTimeOffset.UtcNow);
                var crow=LocalBlackCrowCounts.Read(assets,DateTimeOffset.UtcNow);
                await Send(LocalEvildomWarPackets.RemainingOpcode,LocalEvildomWarPackets.Remaining(LocalEvildomWarRules.CountDungeon,war.Daily,war.Weekly));
                foreach(uint dungeon in LocalBlackCrowCounts.Dungeons)
                    await Send(LocalEvildomWarPackets.RemainingOpcode,LocalEvildomWarPackets.Remaining(dungeon,crow.DailyRemaining,crow.WeeklyRemaining));
                await LocalExileModule.ProjectCountsAsync(context,assets,ct);
                await LocalDungeonSpecialRewardsModule.ProjectAsync(context,0,ct);
            }
            if(!NativeGameCodec.Enabled)return;
            if(topics.Contains("adventure"))
            {
                var (profile,counters)=await LocalAdventureModule.Bootstrap(context,ct);
                if(profile.Length!=0)await Send(LocalAdventurePackets.ProfileOpcode,profile);
                await Send(1883,counters);
                await LocalAdventureModule.ProjectAsync(context,assets,adventure,ct);
                if(await LocalAdventureModule.ProgressAsync(context.Session,ct) is {} progress)
                {
                    await Send(LocalAdventurePackets.ProgressOpcode,progress);
                    await LocalQuestsModule.ProjectEquipmentSlotsAsync(context,0,character,ct);
                }
            }
            if(topics.Contains("s9a1_aiolite_mining"))
            {
                var state=await store.ReadMiningAsync(outcome.Account,ct);
                state.Settle(DateTimeOffset.UtcNow);
                var body=NativeEventClock.Project(1981,Template(1981),now);
                LocalFateModule.ProjectMining(state,body);
                // 非 0 动作号只刷新已打开的面板，不会退回加载页。
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,3);
                await Send(1981,body);
            }
            if(topics.Contains("wise_dnf_life"))
                await Send(2035,await LocalWiseDnfLifeModule.Bootstrap(context.Session,Template(2035),now,ct));
            if(topics.Contains("spec_event"))
                await Send(538,await LocalFissureWatcherModule.Bootstrap(context.Session,Template(538),ct));
            if(topics.Contains("weekly_mission"))await LocalWeeklyMissionModule.PushAsync(context,0,true,ct);
            if(topics.Contains("return_system")&&await LocalSupportGiftModule.AttendanceBootstrap(context.Session,ct) is {} attendance)
                await Send(1811,attendance);
            if(topics.Contains("period_connection")&&await LocalPeriodConnectionModule.TryBootstrap(context.Session,ct) is {} period)
                await Send(1761,period);
        },CancellationToken.None);
    }
}
