using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task DuelSkillAutoTcp()
    {
        await using var f=await Fixture.Create(initialTp:3,duelChannels:true);ushort id;byte[]? learnedSnapshot=null;
        using(var town=await f.Open())
        {
            await LocalEntryTests.List(town);id=await LocalEntryTests.Create(town,"DUELSKILL",2);
            await SelectTown(f,town,id,3);await Learn(town,6);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Sql("UPDATE local_entry_characters SET level=50");
        var executor=new LocalSkillsExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        CommandContext? old=null;string saved="";
        foreach(int channelId in new[]{501,252})
        {
            using var duel=await f.Open(channelId);
            await LocalEntryTests.Send(duel,4,[0,0],2);await LocalEntryTests.ReadExpected(duel,1,4,2);
            await LocalEntryTests.ReadExpected(duel,0,1378,2);
            // Selected alone is not enough. A refused reset releases the UI's
            // busy flag with the current snapshot and never refunds SP.
            string before=CharacterFacts(f.Database);
            await Reset(duel,[0,1],[0,7,0],3);Check.Equal(before,CharacterFacts(f.Database));
            await LocalEntryTests.Send(duel,120,[],4);await LocalEntryTests.ReadExpected(duel,1,120,4);
            await Until(duel,4,41);
            foreach(ushort op in new ushort[]{561,21,356,19})
            {
                var packet=await LocalEntryTests.ReadExpected(duel,0,op,op==356?(ushort)0:(ushort)4);
                if(op==19)Check.Bytes(learnedSnapshot!,packet.Body);
            }
            await LobbyBarrier(duel,5);
            Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
            var point=LocalTownRules.Point(f.Character);var channel=f.Owner.Snapshot.Get<LocalChannelState>()!;
            await Denied(channel with {Ready=false});
            await Denied(channel with {Kind=LocalChannelKind.Town});
            await Denied(channel with {Position=channel.Position! with {Town=38}});
            await Denied(LocalArcadeState.Empty with {Closed=false});
            await Denied(LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Selecting});
            await Denied(f.Account with {Selected=f.Character with {Level=49}});
            Sql("CREATE TRIGGER fail_duel_skill BEFORE UPDATE OF gameplay_json ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'duel skill rollback'); END");
            before=CharacterFacts(f.Database);
            await Reset(duel,[0,1],[0,7,0],6);Check.Equal(before,CharacterFacts(f.Database));
            Sql("DROP TRIGGER fail_duel_skill");
            await Reset(duel,[0,1],[1,0,1],7);
            Check.Equal((ushort)13,f.Character.Gameplay.Progression.Sp);Check.Equal((ushort)3,f.Character.Gameplay.Progression.Tp);
            string reset=CharacterFacts(f.Database);
            await Reset(duel,[1,1],[1,1,1],8);Check.Equal(reset,CharacterFacts(f.Database));
            // The native special training mode is a different skill contract;
            // opening the lobby must not silently reinterpret it as ordinary.
            await Reset(duel,[0,3],[0,19,0],9);Check.Equal(reset,CharacterFacts(f.Database));
            Sql("CREATE TRIGGER fail_duel_learn BEFORE UPDATE OF gameplay_json ON local_entry_characters WHEN NEW.gameplay_json<>OLD.gameplay_json BEGIN SELECT RAISE(ABORT,'duel learning rollback'); END");
            await LocalEntryTests.Send(duel,29,Convert.FromHexString("00010A00000101"),10);
            Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(duel,1,29,10)).Body);
            Check.Equal(reset,CharacterFacts(f.Database));Sql("DROP TRIGGER fail_duel_learn");
            await Learn(duel,11);saved=CharacterFacts(f.Database);
            await LocalEntryTests.Send(duel,29,Convert.FromHexString("00010A00000101"),12);
            Check.Bytes([0,18,0],(await LocalEntryTests.ReadExpected(duel,1,29,12)).Body);
            await LobbyBarrier(duel,13);Check.Equal(saved,CharacterFacts(f.Database));
            Check.Equal(point,LocalTownRules.Point(f.Character));Check.Equal(channel,f.Owner.Snapshot.Get<LocalChannelState>()!);
            old=new(f.Account.OwnerGuid,f.Owner.Snapshot);
            duel.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        }
        using var returned=await f.Open();await LocalEntryTests.List(returned);await SelectTown(f,returned,id,20);
        Check.Equal(saved,CharacterFacts(f.Database));Check.Equal((ushort)3,f.Character.Gameplay.Progression.Sp);
        Check.Equal((byte)1,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Level);
        var expired=await executor.ExecuteAsync(new LocalSkillResetCommand(0,1),old!.Value,f.Token);
        Check.True(expired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)expired.Outcome!).Result);
        Check.Equal(saved,CharacterFacts(f.Database));

        async Task Denied(IModuleState state)
        {
            string before=CharacterFacts(f.Database);var snapshot=f.Owner.Snapshot;
            var changed=snapshot with {Modules=snapshot.Modules!.SetItem(state.GetType(),state)};
            foreach(SessionCommand command in new SessionCommand[]{new LocalSkillResetCommand(0,1),new LocalSkillTrainCommand(new(0,1,[new(10,1,false)]))})
            {
                var effect=await executor.ExecuteAsync(command,new(f.Account.OwnerGuid,changed),f.Token);
                Check.True(effect.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)effect.Outcome!).Result);
            }
            Check.Equal(before,CharacterFacts(f.Database));
        }
        async Task Learn(Socket socket,ushort sequence)
        {
            await LocalEntryTests.Send(socket,29,Convert.FromHexString("00010A00000101"),sequence);
            Check.Bytes(Convert.FromHexString("01000300030001010A00010001"),(await LocalEntryTests.ReadExpected(socket,1,29,sequence)).Body);
            learnedSnapshot=(await LocalEntryTests.ReadExpected(socket,0,19,sequence)).Body;
        }
        static async Task Reset(Socket socket,byte[] body,byte[] expected,ushort sequence)
        {
            await LocalEntryTests.Send(socket,483,body,sequence);
            var snapshot=await LocalEntryTests.ReadExpected(socket,0,19,sequence);
            if(expected[0]==1)AssertSkills(snapshot.Body,13,3);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,1,483,sequence)).Body);
        }
        static async Task LobbyBarrier(Socket socket,ushort sequence)
        {await Barrier(socket,sequence);await LocalEntryTests.ReadExpected(socket,0,2,sequence);}
        void Sql(string text)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Database,Pooling=false}.ToString());db.Open();
            using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
        }
    }
}
