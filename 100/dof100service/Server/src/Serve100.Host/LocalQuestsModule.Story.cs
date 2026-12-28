using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

public sealed partial class LocalQuestsModule
{
    internal IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> StoryRoutes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,ILocalDungeonCatalog dungeons)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:15 or 16 or 72}
                ?new(route.Key,new StoryTransition(this,dungeons,route.Value)):route;
    }

    private sealed class StoryTransition(LocalQuestsModule module,ILocalDungeonCatalog dungeons,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 选图器在 N27 时读取任务书。只在打开时刷新，不能在目标确认时重建窗口。
            if(packet.Opcode==15&&NativeGameCodec.Enabled&&LocalDungeonPackets.ReadSelector(packet.Body)==0
                &&context.Session.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle})
                await module.RefreshStoryAsync(context,packet.Sequence,token);
            var before=packet.Opcode==16?context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Quests:null;
            var result=await inner.HandleAsync(packet,context,token);
            if(before is not null&&context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading}
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} entered
                &&entered.Gameplay.Quests.Active.Keys.Any(id=>!before.Active.ContainsKey(id))
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                await module.ProjectAsync(context,packet.Sequence,entered,assets,token);
            if(packet.Opcode!=72||context.Session.Snapshot.Get<LocalDungeonSettlementState>() is not
                {ExitStoryQuest:>0,ResultSent:true} exit)return result;
            if(result.Outcome=="LocalDungeonSettlementExited"&&NativeGameCodec.Enabled&&exit.ExitOption is 1 or 2)
                await module.RefreshStoryAsync(context,packet.Sequence,token);
            // 不把单独的选图、预选、重试或回城当成“开始下个任务”。外层确认不再回第二个 ACK72。
            if(result.Outcome=="LocalDungeonSettlementExitConfirmed"&&exit.ExitOption==1)
                await module.ContinueStoryAsync(context,packet.Sequence,exit,dungeons,token);
            return result;
        }
    }

    private async ValueTask RefreshStoryAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} character} account
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets
            ||!character.Gameplay.Quests.Active.Keys.Any(id=>_quests.Get(id) is
                {Grade:"epic" or "episode",DestinationDungeons.IsEmpty:false}))return;
        var chapters=LocalStoryBooks.Read(account,character,_quests.StoryBookIds);
        var projection=ProjectionPackets(LocalStoryBooks.ForOffers(character,chapters),assets,_quests,channel:snapshot.Get<LocalChannelState>());
        await Send(561,projection.Single(p=>p.Opcode==561).Body);
        await Send(342,projection.Single(p=>p.Opcode==342).Body);
        foreach(var packet in StoryPackets(chapters,character.Name))await Send(packet.Opcode,packet.Body);
        await Send(21,projection.Single(p=>p.Opcode==21).Body);
        ValueTask Send(ushort opcode,byte[] body)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }

    private async ValueTask ContinueStoryAsync(RouteContext context,ushort sequence,LocalDungeonSettlementState exit,
        ILocalDungeonCatalog dungeons,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(exit is not {ExitOption:1,ResultSent:true}||exit.RunId==Guid.Empty
            ||snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account
            ||!exit.Exited(account,snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty)
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets
            ||_quests.Get(exit.ExitStoryQuest) is not {StorySuccessor:>0,Data:[var map],SelectionRewardRows.IsEmpty:true,
                Materials.IsEmpty:true,GoldRequirement:0,CascadeClear.IsEmpty:true} current||!Simple(current)
            ||!LocalQuestsRules.IsCurrentDungeonCandidate(character,current,_quests)
            ||character.Gameplay.Quests.Active[current.Id] is not {Remaining:[0]} active
            ||!active.Receipts.Any(key=>key.StartsWith($"dungeon-room-clear:{exit.RunId:N}:",StringComparison.Ordinal)
                &&key.EndsWith(":"+map,StringComparison.Ordinal))
            ||_quests.Get(current.StorySuccessor) is not {Required:[[var previous]],AcceptItems.IsEmpty:true} next
            ||previous!=current.Id||next.Grade!=current.Grade||!Simple(next)
            ||character.Gameplay.Quests.Active.ContainsKey(next.Id))return;

        // 先用不可变角色预演入场资格，不写存档。只有下一张任务迷宫确实可用才交当前任务。
        try
        {
            var completed=LocalQuestsRules.MarkCompleted(character,current);
            if(LocalQuestsRules.AcceptanceIssue(completed,next,_quests) is not null)return;
            var preview=LocalQuestsRules.Accept(completed,assets,next,_quests,advanceTownRange:false);
            if(!dungeons.AvailableForCharacter(exit.ExitGate,preview).Contains(exit.ExitDungeon)
                ||dungeons.GetForCharacter(exit.ExitGate,exit.ExitDungeon,preview,next.Id,[next.Id],0) is not {} maze
                ||!maze.QuestConnections.Contains(next.Id))return;
        }
        catch(InvalidDataException ex)
        {
            await context.RecordResultAsync("StoryContinuationSkipped",$"quest={current.Id}; next={next.Id}; reason={ex.Message}");
            return;
        }

        // 复用 C34 和 C31 的角色事务、奖励收据和客户端通知。不能走 GM 或改写入场 hint。
        var handler=new Handler(this);
        var handIn=await handler.ExecuteAsync(new LocalQuestCompleteCommand(current.Id),(34,sequence),context,token);
        if(handIn.Outcome!="LocalQuestsCompleted")return;
        var accepted=await handler.ExecuteAsync(new LocalQuestAcceptCommand(next.Id),(31,sequence),context,token);
        await context.RecordResultAsync("StoryContinuation",$"quest={current.Id}; next={next.Id}; result={accepted.Outcome}; dungeon={exit.ExitDungeon}");

        bool Simple(LocalQuestDefinition quest)=>quest is {Grade:"episode" or "epic",Kind:LocalQuestKind.ClearMap,
            UnsupportedReason:null,Parent:0,AdvancementChain:0,AwakeningAward:null,Answers.IsEmpty:true,
            DestinationDungeons:[var dungeon]}&&dungeon==exit.ExitDungeon;
    }
}
