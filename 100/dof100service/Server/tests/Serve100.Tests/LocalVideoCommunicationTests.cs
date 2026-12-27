using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalVideoCommunicationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Video communication uses PVF device guide and matching remote NPC independent of quest ID",SyntheticResources);
        yield return("Video communication actual PVF resolves Melvin and princess remote calls",ActualResources);
        yield return("Video communication rejects malformed menu, stale actors and invalid single-goal state",CallGuards);
    }

    // 合成资源：epic 主线 MeetNpc，单行目标 NPC + 单个前置任务（资源形状与真实
    // 3734/3741 一致，便于逐项做负例）。
    private const string Device="14 1 78 -1 `[bottom]`";
    private static LocalQuestDefinition Call(ushort id,int npc,ushort previous,string guide=Device,int? complete=null)=>LocalQuestCatalog.Parse(id,$"""
        [grade]
        `[epic]`
        [job]
        `[all]`
        [level]
        44 255
        [type]
        `[meet npc]`
        [sub type]
        -1
        [int data]
        {npc}
        [/int data]
        [complete npc index]
        {complete??npc}
        [go guide]
        {guide}
        [pre required quest]
        {previous}
        [/pre required quest]
        """);

    private static Task SyntheticResources()
    {
        var call=Call(3734,2000,3733);
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(call));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(Call(3741,2001,3740)));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(Call(19999,32001,3210)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,2000,3733,complete:2001)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,78,3733)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,2000,3734)));
        foreach(string guide in new[]{"","14 1 77 -1 `[bottom]`","14 2 78 -1 `[bottom]`","14 1 78 -1 `[top]`",Device+" 1"})
            Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,2000,3733,guide)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Grade="side"}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Parent=1}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Subtype=0}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Kind=LocalQuestKind.SeekAndMeetNpc}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Data=ImmutableArray.Create(2000,2001)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Materials=ImmutableArray.Create(new LocalQuestItemRequirement(3033,1))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Rewards=ImmutableArray.Create(new LocalQuestItemRequirement(3033,1))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {RewardRows=[new(new(3033,1),0)]}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {GoldAward=1}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Required=[]}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Children=ImmutableArray.Create((ushort)3758)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {DestinationDungeons=ImmutableArray.Create(80)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Required=ImmutableArray.Create(ImmutableArray.Create((ushort)3733,(ushort)3732))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {UnsupportedReason="unsupported"}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(null));
        return Task.CompletedTask;
    }

    private sealed class Catalog(LocalQuestDefinition quest):ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public ImmutableArray<LocalQuestDefinition> All=>[quest,quest with {Id=quest.Required[0][0],Required=[],VideoCallNpc=0}];
        public uint ExperienceReward(LocalQuestDefinition definition,byte level)=>0;
    }
    private sealed record Seed(LocalAccountSnapshot Account):SessionCommand;
    private sealed record Ready(LocalAccountSnapshot Account):IModuleOutcome
    {
        public string Status=>"Ready";
        public ImmutableArray<IModuleState> StateChanges=>[Account];
    }
    private sealed class Owner:ICommandExecutor
    {
        public int Triggered,Completed;
        public bool ChangedActor;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("Seed",new Ready(seed.Account)));
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            if(command is LocalQuestTriggerCommand trigger)
            {
                Triggered++;
                var c=account.Selected!;
                var q=c.Gameplay.Quests;
                var active=q.Active[trigger.Id] with {Remaining=[0],NpcMet=true};
                c=c with {Id=ChangedActor?(ushort)9:c.Id,Gameplay=c.Gameplay with {Quests=q with {Active=q.Active.SetItem(trigger.Id,active)}}};
                return ValueTask.FromResult(new CommandEffect("Trigger",new LocalGameplayOutcome(LocalGameplayStatus.Progressed,
                    account with {Selected=c,Characters=[c]},null,QuestId:trigger.Id)));
            }
            if(command is not LocalQuestCompleteCommand)throw new InvalidOperationException();
            Completed++;
            return ValueTask.FromResult(new CommandEffect("Complete",new LocalGameplayOutcome(LocalGameplayStatus.Rejected,account,null)));
        }
    }
    private static async Task CallGuards()
    {
        var call=Call(19999,32001,3210);
        var routes=new LocalVideoCommunicationModule(new Catalog(call)).Routes([]).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var owner=new Owner();await using var session=new GameSession(8,owner);
        var context=new RouteContext(session,(_,_)=>throw new InvalidOperationException("No projection on rejection"),(_,_)=>ValueTask.CompletedTask);
        async Task TryCall(ushort op,byte[] body,ImmutableArray<uint> remaining,bool stale=false,bool prerequisite=true)
        {
            var quest=new LocalActiveQuest(call.Hash,remaining,ImmutableHashSet<string>.Empty);
            var c=new LocalCharacter(1,0,"Tom",0,100,1,1,new(ImmutableDictionary<string,long>.Empty),14,1,1,1,5,0,"resource")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
                    {Active=LocalQuestState.Empty.Active.Add(call.Id,quest),
                     Cleared=prerequisite?LocalQuestState.Empty.Cleared.Add(3210,1):LocalQuestState.Empty.Cleared}}};
            await session.SubmitAsync(new Seed(new(session.Account,stale?Guid.NewGuid():session.Id,1,LocalEntryPhase.TownReady,[c],c)));
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await routes[op].HandleAsync(packet,context,default);
            Check.Equal("LocalVideoCommunicationRejected",result.Outcome);
        }
        await TryCall(467,[1],[1]);await TryCall(194,[],[1],stale:true);
        await TryCall(467,[],[]);await TryCall(194,[],[1,1]);
        await TryCall(467,[],[1],prerequisite:false);
        Check.Equal(0,owner.Triggered);Check.Equal(0,owner.Completed);
        owner.ChangedActor=true;
        await TryCall(467,[],[1]);Check.Equal(1,owner.Triggered);Check.Equal(0,owner.Completed);
        owner.ChangedActor=false;
        await TryCall(467,[0,0],[1]);await TryCall(194,[],[1]);
        Check.Equal(3,owner.Triggered);Check.Equal(2,owner.Completed);
    }

    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare([3734,3741]);
        var melvin=quests.Get(3734)!;var princess=quests.Get(3741)!;
        Check.True(melvin.UnsupportedReason is null&&princess.UnsupportedReason is null);
        Check.True(melvin.Kind==LocalQuestKind.MeetNpc&&princess.Kind==LocalQuestKind.MeetNpc);
        Check.True(melvin is {Grade:"epic",Parent:0,Subtype:-1});
        Check.True(melvin.Data.SequenceEqual(new[]{2000})&&princess.Data.SequenceEqual(new[]{2001}));
        Check.True(melvin.Required.Length==1&&melvin.Required[0].SequenceEqual(new ushort[]{3733}));
        Check.True(princess.Required.Length==1&&princess.Required[0].SequenceEqual(new ushort[]{3740}));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(melvin));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(princess));
        Check.Equal(2000,melvin.VideoCallNpc);Check.Equal(2001,princess.VideoCallNpc);
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(melvin with {Data=ImmutableArray.Create(2001)}));
        return Task.CompletedTask;
    }
}
