using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MainlineCinematicTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mainline town cinematic3187 freezes movie122 town guide and native implicit callback",Town);
        yield return("Mainline dungeon cinematic commits loaded map receipt and recovers one claim after new owner reconnect",Dungeon);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Mainline actual eleven cinematic quests freeze two town and nine dungeon movie resources",ActualResources);
    }
    private static Task ActualResources()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var expected=new (ushort Quest,uint Movie,uint Map)[]{(3272,420,70147),(3599,2406,76114),(3858,2710,70487),
            (3984,2843,76979),(3987,2845,76997),(3991,2863,77037),(4861,2910,312203),(4862,2911,312205),(4863,2912,312207)};
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare(expected.Select(x=>x.Quest).Concat(new ushort[]{3158,3187}));
        foreach(var row in expected)
        {
            var q=catalog.Get(row.Quest)!;Check.True(q.UnsupportedReason is null);Check.Equal(LocalQuestKind.Cinematic,q.Kind);
            Check.Equal(row.Movie,q.DungeonCinematicTarget!.Movie);Check.Equal(row.Map,q.DungeonCinematicTarget.Map);
            Check.Equal(64,q.DungeonCinematicTarget.ResourceHash.Length);Check.True(!q.DestinationDungeons.IsEmpty);
            Check.True(q.TownCinematicTarget is null);
        }
        Check.Equal(new LocalQuestTownCinematicTarget(121,39,0),catalog.Get(3158)!.TownCinematicTarget!);
        Check.Equal(new LocalQuestTownCinematicTarget(122,39,1),catalog.Get(3187)!.TownCinematicTarget!);
        return Task.CompletedTask;
    }
    private const string Core="[grade]\n`[epic]`\n[type]\n`[look cinematic]`\n[sub type]\n-1\n[int data]\n122\n[/int data]\n";
    private static Task Town()
    {
        string text=Core+"[go guide]\n39 1 148 -1 `[bottom]`\n[pre required quest]\n3186\n[/pre required quest]\n";
        var q=LocalQuestCatalog.Parse(3187,text);Check.Equal(new LocalQuestTownCinematicTarget(122,39,1),q.TownCinematicTarget!);
        var catalog=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(3186,LocalGameplayRulesTests.MeetNpc),q);
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true);
        var c=new LocalCharacter(1,0,"CINEMA",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),39,1,450,234,5,3,"HASH"){Gameplay=profile};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        Check.True(LocalQuestsRules.AcceptanceIssue(c,q,catalog) is not null);
        c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3186,1)}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(c,q,catalog) is null);
        c=LocalQuestsRules.Accept(c,assets,q,catalog);Check.Equal(1U,LocalQuestsRules.Remaining(c,assets,q,catalog));
        var native=LocalQuestsPackets.ReadTrigger(Convert.FromHexString("2100730C0000"));Check.Equal((ushort)3187,native.Id);Check.True(!native.HasExplicitTrigger);
        foreach(var wrong in new[]{c with {Town=38},c with {Area=0}})
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(wrong,assets,q,0,0,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,q,0,0,catalog,hasExplicitTrigger:true));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,q,0,1,catalog));
        var done=LocalQuestsRules.Trigger(c,assets,q,0,0,catalog);Check.Equal(0U,LocalQuestsRules.Remaining(done,assets,q,catalog));
        Check.True(done.Gameplay.Quests.Active[q.Id].Receipts.SetEquals(new[]{"cinematic:122"}));
        Check.True(ReferenceEquals(done,LocalQuestsRules.Trigger(done,assets,q,0,0,catalog)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3187,Core));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3187,text+"[dungeon info]\n33 -1\n[/dungeon info]\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3187,text+"[auto accept]\n`enter town` 40\n"));
        return Task.CompletedTask;
    }
    private static async Task Dungeon()
    {
        var q=LocalQuestCatalog.Parse(3272,Core.Replace("122","420",StringComparison.Ordinal)+"[dungeon info]\n33 -1\n[/dungeon info]\n")
            with {DungeonCinematicTarget=new(420,70147,new string('A',64))};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(q);
        var f=await QuestCinematicTests.Fixture.Create("mainline-dungeon",catalog:catalog);
        var room=new LocalDungeonRoom(0,0,70147,[]);var other=new LocalDungeonRoom(1,0,70148,[]);
        var def=new LocalDungeonDefinition(33,1,0,1,0,room){Rooms=[room,other],ResourceHash=new string('B',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,7,[33],def)
            {Room=room,RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0),((byte)1,(byte)0))};
        CommandContext Context(LocalDungeonState? value)=>new(f.Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
                .Add(typeof(LocalQuestAcceptReplay),f.Replay).Add(typeof(LocalDungeonState),value??LocalDungeonState.Empty)));
        async Task<LocalGameplayOutcome> Apply(SessionCommand command,LocalDungeonState? value,LocalGameplayStatus expected,bool discard=false)
        {
            var effect=await f.Executor().ExecuteAsync(command,Context(value),default);using var prepared=effect.Prepared;
            if(discard){Check.True(prepared is not null);return (LocalGameplayOutcome)prepared!.Success.Outcome!;}
            var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);var result=(LocalGameplayOutcome)publication.Outcome!;
            Check.Equal(expected,result.Result);
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;f.Replay=result.QuestReplay??f.Replay;}return result;
        }
        var callback=new LocalQuestTriggerCommand(3272,0,0);
        await Apply(new LocalQuestAcceptCommand(3272),run,LocalGameplayStatus.Accepted);
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3272].Remaining[0]);
        await Apply(new LocalQuestCompleteCommand(3272),run,LocalGameplayStatus.Rejected);
        foreach(var invalid in new LocalDungeonState?[]{null,run with {Phase=LocalDungeonPhase.Loading},run with {Room=other},
            run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1}})
            await Apply(callback,invalid,LocalGameplayStatus.Rejected);
        await Apply(callback with {HasExplicitTrigger=true},run,LocalGameplayStatus.Rejected);
        await Apply(callback with {Increment=1},run,LocalGameplayStatus.Rejected);
        string pending=f.Facts();await Apply(callback,run,LocalGameplayStatus.Progressed,discard:true);Check.Equal(pending,f.Facts());
        f.Sql("CREATE TRIGGER movie_callback_failure BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'movie callback failure'); END");
        try{await Apply(callback,run,LocalGameplayStatus.PersistenceFailure);}finally{f.Sql("DROP TRIGGER movie_callback_failure");}
        Check.Equal(pending,f.Facts());
        await Apply(callback,run,LocalGameplayStatus.Progressed);Check.Equal(1,f.Assets.Receipts.Count);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[3272].Remaining[0]);Check.True(f.Assets.Receipts.Single().Key.StartsWith("dungeon-cinematic:420:",StringComparison.Ordinal));
        string saved=f.Facts();await Apply(callback,run,LocalGameplayStatus.Progressed);Check.Equal(saved,f.Facts());
        await Apply(callback,run with {RunId=Guid.NewGuid()},LocalGameplayStatus.Progressed);Check.Equal(saved,f.Facts());
        await Apply(callback,null,LocalGameplayStatus.Rejected);
        LocalQuestCinematic.RequireCompleted(f.Account.Selected!,f.Assets,q,run with {Room=other},f.Account);
        LocalQuestCinematic.RequireCompleted(f.Account.Selected!,f.Assets,q,null,f.Account);
        var durable=f.Assets;
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable with {Receipts=durable.Receipts.Clear()},q,run,f.Account));
        var callbackReceipt=durable.Receipts.Single();
        foreach(var mutation in new (string Field,JsonNode Value)[]{("Character",JsonValue.Create((ushort)(f.Account.Selected!.Id+1))!),
            ("ObjectiveHash",JsonValue.Create(new string('C',64))!),("MovieHash",JsonValue.Create(new string('D',64))!),
            ("Run",JsonValue.Create(Guid.NewGuid())!),("Map",JsonValue.Create(70148U)!)})
        {
            var input=JsonNode.Parse(callbackReceipt.Value.Input)!;input[mutation.Field]=mutation.Value;
            var forged=durable with {Receipts=durable.Receipts.SetItem(callbackReceipt.Key,callbackReceipt.Value with {Input=input.ToJsonString()})};
            Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,forged,q,null,f.Account));
        }
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable,q with {Hash=new string('E',64)},null,f.Account));
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable,
            q with {DungeonCinematicTarget=q.DungeonCinematicTarget! with {ResourceHash=new string('F',64)}},null,f.Account));
        var oldAccount=f.Account;
        await f.Reconnect(Guid.NewGuid());
        Check.True(oldAccount.OwnerGuid!=f.Account.OwnerGuid);Check.True(oldAccount.Epoch!=f.Account.Epoch);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[3272].Remaining[0]);
        Check.Equal(callbackReceipt.Value.Input,f.Assets.Receipts[callbackReceipt.Key].Input);
        Check.Throws<InvalidDataException>(()=>LocalQuestCinematic.RequireCompleted(f.Account.Selected!,durable,q,null,f.Account));
        await Apply(callback,null,LocalGameplayStatus.Rejected);
        saved=f.Facts();
        f.Sql("CREATE TRIGGER movie_claim_failure BEFORE UPDATE OF receipts_json ON local_character_receipts BEGIN SELECT RAISE(ABORT,'movie claim failure'); END");
        try{await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.PersistenceFailure);}finally{f.Sql("DROP TRIGGER movie_claim_failure");}
        Check.Equal(saved,f.Facts());
        await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.Completed);Check.Equal(2,f.Assets.Receipts.Count);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3272]);
        saved=f.Facts();await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.Completed);Check.Equal(saved,f.Facts());
        await f.Reconnect(Guid.NewGuid());saved=f.Facts();
        await Apply(new LocalQuestCompleteCommand(3272),null,LocalGameplayStatus.Completed);Check.Equal(saved,f.Facts());
        Check.Equal(2,f.Assets.Receipts.Count);
    }
}
