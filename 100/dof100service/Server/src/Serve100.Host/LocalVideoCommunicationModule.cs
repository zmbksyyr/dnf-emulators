using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 斯曼工业基地「视频通信装置」：点击米娅·里克特通话时，客户端会发 class1
/// opcode 194（老流程）或空体 467（确认/菜单），服务端没有原生实现时完全无回复
/// （表现为“点通话/确认没反应”）。原生表现应由服务端创建蓝色区域的投影 NPC，
/// 点击投影再完成见面任务；目前协议细节未破解，这里先按“远程见面任务”直接
/// 走普通见面回调+任务完成事务，保证主线可以继续（投影表现后续再补）。
/// 任务目录从 [go guide] 指向 14/1 米娅通信器且交付 NPC 与见面目标一致的资源读取远程 NPC。
/// </summary>
public sealed class LocalVideoCommunicationModule(ILocalQuestCatalog quests)
{
    public const ushort Opcode=194;
    // 同一视频通信装置的菜单/确认交互在新客户端会先发空体 class1 467。
    public const ushort MenuOpcode=467;
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Opcode),new Handler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,MenuOpcode),new Handler(quests));
    }
    public static bool IsVideoCallQuest(LocalQuestDefinition? quest)
    {
        return quest is {UnsupportedReason:null,Kind:LocalQuestKind.MeetNpc,Subtype:-1,Grade:"epic",Parent:0,
                VideoCallNpc:>0,AwakeningAward:null,GoldAward:0,GoldRequirement:0,TpAward:0,LevelExperiencePercent:0}
            &&quest.Data is [var npc]&&npc==quest.VideoCallNpc
            &&quest.Required is [[>0 and var previous]]&&previous!=quest.Id
            &&quest.Materials.IsEmpty&&quest.Rewards.IsEmpty&&quest.RewardRows.IsEmpty&&quest.SelectionRewardRows.IsEmpty
            &&quest.Children.IsEmpty&&quest.DestinationDungeons.IsEmpty&&quest.SkillEffects.IsEmpty&&quest.CascadeClear.IsEmpty;
    }
    private static LocalQuestDefinition? FindCall(LocalCharacter character,ILocalQuestCatalog catalog)
    {
        foreach(var (id,active) in character.Gameplay.Quests.Active)
        {
            var q=catalog.Get(id);
            if(q?.Id!=id||!IsVideoCallQuest(q)||LocalQuestsRules.AcceptanceIssue(character,q,catalog) is not null)continue;
            if(active.ObjectiveHash!=q.Hash||active.Remaining.IsDefaultOrEmpty||active.Remaining.Length!=1
                ||active.Remaining[0]==0&&!active.NpcMet)continue;
            return q;
        }
        return null;
    }
    private sealed class Handler(ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==MenuOpcode&&packet.Body.AsSpan().IndexOfAnyExcept((byte)0)>=0)
                return new("LocalVideoCommunicationRejected","Video menu requires an empty request");
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var character=account?.Selected;
            if(character is null||account!.Phase!=LocalEntryPhase.TownReady||!LocalEntryRules.Owns(account,context.Session.Id,context.Session.Account))
                return new("LocalVideoCommunicationRejected","Video call requires a ready town character");
            var call=FindCall(character,quests);
            if(call is null)
                return new("LocalVideoCommunicationRejected","Video call requires an active remote-meet objective");
            ushort questId=call.Id;
            var trigger=await context.Session.SubmitAsync(new LocalQuestTriggerCommand(questId,0,0),token);
            var triggerOutcome=trigger.Outcome as LocalGameplayOutcome
                ??throw new ProtocolException("Video call trigger returned an unexpected owner result");
            if(triggerOutcome.Result==LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Video call owner lease lost");
            if(triggerOutcome.Account is not {Phase:LocalEntryPhase.TownReady,Selected:{} selected}
                ||!LocalEntryRules.Owns(triggerOutcome.Account,context.Session.Id,context.Session.Account)
                ||selected.Id!=character.Id||triggerOutcome.Account.Epoch!=account.Epoch
                ||!selected.Gameplay.Quests.Active.TryGetValue(questId,out var active)
                ||active.ObjectiveHash!=call.Hash||!active.NpcMet||active.Remaining.IsDefaultOrEmpty||active.Remaining.Length!=1||active.Remaining[0]!=0
                ||triggerOutcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure)
            {
                await context.RecordResultAsync("LocalVideoCommunicationRejected",
                    $"opcode={packet.Opcode}; quest={questId}; phase=trigger; result={triggerOutcome.Result}; reason={triggerOutcome.Reason}; UI=NOT_OBSERVED");
                return new("LocalVideoCommunicationRejected",triggerOutcome.Reason);
            }
            var complete=await context.Session.SubmitAsync(new LocalQuestCompleteCommand(questId),token);
            var outcome=complete.Outcome as LocalGameplayOutcome
                ??throw new ProtocolException("Video call completion returned an unexpected owner result");
            await context.RecordResultAsync("LocalVideoCommunication"+outcome.Result,
                $"opcode={packet.Opcode}; quest={questId}; character={outcome.Account.Selected?.Id}; revision={outcome.Account.Selected?.Revision}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            if(outcome.Result is LocalGameplayStatus.LeaseLost)throw new ProtocolException("Video call owner lease lost");
            bool done=outcome.Result is LocalGameplayStatus.Completed or LocalGameplayStatus.Unchanged
                &&outcome.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(questId)!=0;
            if(!done)return new("LocalVideoCommunicationRejected",outcome.Reason);
            var characterAfter=outcome.Account.Selected!;
            await new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync)
                .ProjectAsync(context,packet.Sequence,characterAfter,outcome.Assets!,token);
            return new("LocalVideoCommunicationCompleted",null);
        }
    }
}
