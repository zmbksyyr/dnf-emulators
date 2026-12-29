using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalSoloSkillsTests
{
    private sealed class Skills:ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is >=301 and <=305
            ?new(id,id!=303,1,1,[1],[],[],[],[],[1],[],0,new('A',64)):null;
    }
    private sealed record Set(LocalAccountSnapshot Account,LocalDungeonState Run):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seeded";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Run];
    }
    private sealed class Seed:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(command switch
            {
                Set s=>new CommandEffect("Seed",s),
                ObserveFrameCommand=>new CommandEffect("Observed"),
                _=>throw new InvalidOperationException("Unexpected lesson action")
            });
    }

    public static async Task Run()
    {
        await using var session=new GameSession(8,new LocalRevivalExecutor(null!,new Seed()));
        var hero=new LocalCharacter(1,0,"lesson",0,75,0,0,new(ImmutableDictionary<string,long>.Empty),39,0,1934,162,0,0,"")
            {Gameplay=new([new(301,1,0),new(302,1,1),new(303,1,2),new(304,0,3)],
                new(0,13,0,0,0,156,0,100,80),LocalQuestState.Empty,true)};
        var account=new LocalAccountSnapshot("local",session.Id,1,LocalEntryPhase.TownReady,[hero],hero);
        var definition=LocalTournamentRules.Freeze(TournamentGameplayTests.Definition(),7);
        var lesson=new LocalSoloLesson("配合",10,false,10,123,true){OpponentLevel=75};
        var run=new LocalDungeonState(session.Id,1,hero.Id,LocalDungeonPhase.Ready,16,[123],definition)
            {SoloLesson=lesson,RunId=Guid.NewGuid(),Room=definition.Start,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var skills=new Skills();
        LocalDungeonState Apply(LocalDungeonState state,ushort id,long ms)
        {
            var context=new CommandContext(session.Id,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalDungeonState),state)));
            var effect=LocalSoloSkills.Record(new(state.RunId,state.DeadActors.Count,id,skills),context,ms);
            Check.True(effect.Prepared is null);
            return effect.Outcome is {} outcome?(LocalDungeonState)outcome.StateChanges.Single():state;
        }
        var first=Apply(run,301,10);
        Check.True(first.SoloSkills is {Combined:false,First:301});
        Check.True(Apply(first,302,12010).SoloSkills?.Combined==true);
        Check.True(Apply(first with {DeadActors=[402]},302,12010).SoloSkills?.Combined==true);
        Check.True(Apply(first with {DeadActors=[402,403]},302,11).SoloSkills is {Combined:false,First:302});
        Check.True(Apply(Apply(first,301,11999),302,12011).SoloSkills is {Combined:false,First:302});
        foreach(var bad in new[]{run with {SoloLesson=null},run with {SoloLesson=lesson with {Combined=false}},
            run with {Phase=LocalDungeonPhase.Loading},run with {Death=new(0,0,0,0,"")},run with {DeathCycle=1},
            run with {DeadActors=[403]},run with {DeadActors=[402,403,404,405]},run with {Epoch=2},
            run with {SoloLessonInvalid=true},run with {InitializedRooms=[]}})
            Check.True(Apply(bad,301,1).SoloSkills is null,
                $"Ineligible C38 accepted. lesson={bad.SoloLesson?.Name} combo={bad.SoloLesson?.Combined} invalid={bad.SoloLessonInvalid} phase={bad.Phase} death={bad.Death!=null}/{bad.DeathCycle} actors={string.Join(",",bad.DeadActors)} epoch={bad.Epoch} initialized={bad.InitializedRooms.Count}");

        await session.SubmitAsync(new Set(account,run));
        var handler=LocalRevivalModule.Routes([]).Single(r=>r.Key.Opcode==38).Value;
        var route=new RouteContext(session,(_,_)=>throw new InvalidOperationException("Unexpected award or ACK"),
            (_,_)=>ValueTask.CompletedTask){Skills=skills};
        async Task Report(ushort id,int length)
        {
            var body=new byte[length];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),id);
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,38,1,false,body,[]);
            Check.Equal(length is 11 or 15,BodyProbes.For(38)!.Accepts(packet));
            await handler.HandleAsync(packet,route,default);
        }
        await Report(301,10);await Report(303,11);await Report(304,15);await Report(305,15);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.SoloSkills is null);
        await Report(301,11);await Report(301,15);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.SoloSkills is {Combined:false});
        await Report(302,15);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.SoloSkills is {Combined:true});
        Check.Equal(account,session.Snapshot.Get<LocalAccountSnapshot>()!);
    }
}
