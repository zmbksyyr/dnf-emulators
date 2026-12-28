using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    // 只模拟已提交的离场；外层确认、交接任务、再次入图均使用正式命令和存储。
    private sealed class GhentExit(Guid runId,ushort questId,ICommandExecutor next):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not LocalDungeonSettlementExitCommand {Action:1,Option:1} exit)
                return next.ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var settled=new LocalDungeonSettlementState(account.OwnerGuid,account.Epoch,account.Selected!.Id,runId,402,true,true)
            {
                ExitOption=exit.Option,ExitBody=Convert.ToBase64String(exit.CompleteBody.AsSpan()),
                ExitGate=12,ExitDungeon=5107,ExitStoryQuest=questId
            };
            var idle=LocalDungeonState.Empty;
            return ValueTask.FromResult(new CommandEffect("LocalDungeonSettlement",
                new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited,account,idle,settled,assets,Apply:true)
                {Return=new LocalRevivalOutcome(LocalRevivalStatus.Returned,account,assets,idle,Apply:true)}));
        }
    }

    private static async Task GhentContinuation(PvfResourceProvider resources,LocalQuestCatalog quests,LocalDungeonCatalog catalog,
        LocalCharacter actor,LocalDungeonState run)
    {
        var towns=new LocalTownRoutes(resources);
        var progression=new LocalProgressionCatalog(resources);progression.Prepare([0]);
        var items=new LocalPvfItemTemplates(resources);
        var id=run.Definition!.QuestConnections.Single();
        var quest=quests.Get(id)!;
        items.Prepare(LocalQuestsRules.Rewards(actor,quest,ushort.MaxValue).Select(r=>r.Template));
        await using var f=await ActivityFixture.New($"ghent-continuation-{id}",(store,inner,_)=>new GhentExit(run.RunId,id,
            new LocalDungeonSettlementExecutor(store,store,new LocalQuestsExecutor(store,quests,progression,items.Get,
                new LocalDungeonExecutor(store,towns,catalog,inner,store,quests,true),towns))));
        var selected=f.Account.Selected!;
        var profile=selected with {Level=actor.Level,Gameplay=selected.Gameplay with {Quests=actor.Gameplay.Quests}};
        profile=LocalDungeonCombatRules.AdvanceRoom(profile,f.Assets,run,run.Room!,quests);
        Check.Equal(0U,profile.Gameplay.Quests.Active[id].Remaining.Single());
        LocalAccountSnapshot account;
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,profile,f.Assets,default))
        {save.Commit();account=save.ProposedAccount;}
        var atGate=account.Selected! with {Town=6,Area=1,X=313,Y=251,Revision=account.Selected!.Revision+1};
        using(var save=await f.Store.PrepareSaveAsync(account,account with {Selected=atGate,Characters=[atGate]},false,default))
        {save.Commit();account=save.Proposed;}
        await f.Reseed(account);

        using var entry=new LocalEntryModule(f.Store,[1],()=>0);
        var module=new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync);
        var routes=module.StoryRoutes(LocalDungeonSettlementModule.Routes(entry.Routes()),catalog)
            .Where(r=>r.Key.Opcode is 15 or 16 or 72).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        ushort sequence=0;
        async Task Send(ushort opcode,string hex)
        {
            f.Frames.Clear();
            await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,
                ++sequence,false,Convert.FromHexString(hex),[]),f.Context,default);
        }
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await Send(72,"010101");
            Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(id));
            Check.True(f.Frames.TakeLast(5).Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,342,690,810,21}));
            await Send(72,"010301");
            var state=f.Account.Selected!.Gameplay.Quests;
            if(id==6373) // 需要 NPC，不能用结算确认代替交付。
            {
                Check.True(state.Active.ContainsKey(id)&&!state.Cleared.ContainsKey(id));
                Check.True(!f.Assets.Receipts.ContainsKey($"quest:{id}"));
                return;
            }
            var next=quest.StorySuccessor;
            Check.True(!state.Active.ContainsKey(id)&&state.Cleared[id]==1&&state.Active[next].Remaining is [1]);
            Check.True(f.Assets.Receipts.ContainsKey($"quest:{id}"));
            var revision=f.Assets.Revision;
            await Send(72,"010301");
            Check.Equal(revision,f.Assets.Revision);
            Check.True(!f.Frames.Any(p=>p.Class==1&&p.Opcode is 31 or 34 or 72));
            await Send(15,"00000000");
            Check.True(f.Frames.Take(5).Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,342,690,810,21}));
            await Send(15,"F3130000");
            Check.True(!f.Frames.Any(p=>p.Opcode==561));
            // 客户端仍提示上一任务（实测 6372 为 E418），应按新任务选择迷宫。
            await Send(16,$"F31300000000000000FFFF0000000000{(byte)id:X2}{id>>8:X2}000000");
            Check.Equal((byte)1,f.Frames.Single(p=>p.Class==1&&p.Opcode==16).Body[0]);
            var entered=f.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.True(entered is {Gate:12,Phase:LocalDungeonPhase.Loading,Definition.Id:5107});
            Check.Equal((byte)(next-6371),entered.Definition!.MazeIndex);
            Check.Equal(id switch{6372=>35926U,6374=>35941U,6377=>292101549U,_=>0U},entered.Room!.MapId);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
