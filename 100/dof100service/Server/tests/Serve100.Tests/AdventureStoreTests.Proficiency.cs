using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    private static async Task Proficiency()
    {
        var session=await Create("proficiency");
        var f=session.Fixture;
        var seed=f.Account.Selected!;
        // The existing lifetime counter includes 12,255,229 points beyond the level cap.
        await f.Save(seed with {Level=100,Gameplay=seed.Gameplay with
            {Progression=seed.Gameplay.Progression with {Experience=5_329_568_951UL}}},f.Assets);
        Sql(session,"UPDATE native_adventure_account SET experience=1598870796");
        session=await session.Reopen();
        f=session.Fixture;
        void Verify(ulong lifetime,ulong overflow,long adventure)
        {
            var character=f.Account.Selected!;
            Check.Equal((byte)100,character.Level);
            Check.Equal(lifetime,character.Gameplay.Progression.Experience);
            Check.Equal(5_317_313_722UL,character.ExperienceBalance.Character);
            Check.Equal(overflow,character.ExperienceBalance.Proficiency);
            Check.Equal($"{lifetime}:{lifetime}:{adventure}:{overflow}",(string)Sql(session,"""
                SELECT p.experience || ':' || h.experience || ':' || a.experience || ':' || g.experience
                FROM native_progress p JOIN native_adventure_high h USING(character_id)
                JOIN character c ON c.id=p.character_id
                JOIN native_adventure_account a ON a.account_id=c.account_id
                JOIN native_adventure_growth_capsule g ON g.account_id=c.account_id
                """)!);
        }
        LocalCharacter Award(uint amount)
        {
            var c=f.Account.Selected!;
            var change=LocalProgressionRules.AddExperience(c.Job,c.Level,c.Stats,c.Gameplay.Progression,
                amount,new LocalGameplayRulesTests.ProgressionCatalog());
            return c with {Level=change.Level,Stats=change.Stats,Gameplay=c.Gameplay with {Progression=change.Progression}};
        }
        Verify(5_329_568_951,12_255_229,1_598_870_796);
        // The seventh credit includes one point carried over from earlier fractional awards.
        for(int kill=1;kill<=9;kill++)
        {
            await f.Save(Award(6267),f.Assets);
            if(kill==7)Verify(5_329_612_820,12_299_098,1_598_883_957);
        }
        Verify(5_329_625_354,12_311_632,1_598_887_717);
        var quest=Award(10086);
        using(var discarded=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,quest,f.Assets,default))
            Check.Equal(5_329_635_440UL,discarded.ProposedAccount.Selected!.Gameplay.Progression.Experience);
        Verify(5_329_625_354,12_311_632,1_598_887_717);
        await f.Save(quest,f.Assets);
        Verify(5_329_635_440,12_321_718,1_598_890_743);

        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var definition=LocalQuestCatalog.Parse(62,LocalGameplayRulesTests.MeetNpc.Replace("1 90","1 100",StringComparison.Ordinal));
        var quests=new LocalGameplayRulesTests.QuestCatalog(definition){Award=10086};
        await using var live=new GameSession(4,new LocalAdventureExecutor(f.Store,Rules,
            new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,
                new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates())),()=>Start));
        await live.SubmitAsync(new LocalLoginCommand());
        await live.SubmitAsync(new LocalSelectCommand(0));
        await live.SubmitAsync(new LocalTownSyncCommand());
        await live.SubmitAsync(new LocalTownSyncCommand());
        var restored=live.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal(5_329_635_440UL,restored.Gameplay.Progression.Experience);
        var frames=new List<WirePacket>();
        var context=new RouteContext(live,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask)
        {
            Proficiency=new LocalProficiencyTable([1000000,1040000,1081600,1124864,1169858,1216652,
                1265319,1315931,1368569,1423311,1480244])
        };
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var actor=LocalActorProjection.Mode1(context,LocalEntryModule.View(restored),true);
            var experience=LocalActorProjection.Experience(context,restored);
            Check.Equal(5_317_313_722UL,BinaryPrimitives.ReadUInt64LittleEndian(actor.AsSpan(28)));
            Check.Equal(5_317_313_722UL,BinaryPrimitives.ReadUInt64LittleEndian(experience.AsSpan(1)));
            Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(7)));
            Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(experience.AsSpan(59)));
            Check.Equal(315614UL,BinaryPrimitives.ReadUInt64LittleEndian(actor.AsSpan(11)));
            Check.Equal(315614UL,BinaryPrimitives.ReadUInt64LittleEndian(experience.AsSpan(63)));
            // 本体四维加成看尾部 +10 的冒险团等级；读到账号累计之前按 1 级。
            uint AdventureLevel(byte[] body)=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(body.Length-12));
            Check.Equal(1u,AdventureLevel(actor));
            var progress=await LocalAdventureModule.ProgressAsync(live,default)??throw new InvalidDataException("Missing account progress");
            Check.Equal(4u,BinaryPrimitives.ReadUInt32LittleEndian(progress.AsSpan(6)));
            Check.Equal(7_090_743UL,BinaryPrimitives.ReadUInt64LittleEndian(progress.AsSpan(14)));
            Check.Equal(12_321_718UL,BinaryPrimitives.ReadUInt64LittleEndian(progress.AsSpan(30)));
            var leveled=LocalActorProjection.Mode1(context,LocalEntryModule.View(restored),true);
            Check.Equal(4u,AdventureLevel(leveled));Check.Equal(actor.Length,leveled.Length);
            var look=LocalActorProjection.Mode0(context,LocalEntryModule.View(restored));
            Check.Equal(4u,BinaryPrimitives.ReadUInt32LittleEndian(look.AsSpan(look.Length-24)));
            Check.Equal((byte)0x08,look[^32]);
            var hidden=LocalEntryPackets.Mode0(LocalEntryModule.View(restored) with {DisplayFlags=0x18});
            Check.Equal(look.Length,hidden.Length);Check.Equal((byte)0x18,hidden[^32]);
            var death=new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                live.Snapshot.Get<LocalAccountSnapshot>()!,null,LocalDungeonState.Empty,Actor:402,ExperienceAward:6267);
            await LocalDungeonCombatModule.ProjectDeathAsync(death,quests,context,1,default,drainPending:false);
            Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{38,37,1337}));
            Check.True(frames[1].Body.SequenceEqual(experience)&&frames[2].Body.SequenceEqual(progress));
            frames.Clear();
            await LocalDungeonCombatModule.ProjectDeathAsync(death with {Result=LocalDungeonCombatStatus.Replay},
                quests,context,2,default,drainPending:false);
            Check.Equal((ushort)38,frames.Single().Opcode);

            var accept=(LocalGameplayOutcome)(await live.SubmitAsync(new LocalQuestAcceptCommand(62))).Outcome!;
            Check.True(accept.Result==LocalGameplayStatus.Accepted,accept.Reason??accept.Status);
            var meet=(LocalGameplayOutcome)(await live.SubmitAsync(new LocalQuestTriggerCommand(62,0,0))).Outcome!;
            Check.True(meet.Result==LocalGameplayStatus.Progressed,meet.Reason??meet.Status);
            var handIn=new LocalQuestsModule(quests,(_,_,_,_,_)=>ValueTask.CompletedTask)
                .Routes([]).Single(r=>r.Key.Opcode==34).Value;
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,34,3,
                [34,0,62,0,255,255,1,0,255,255]),TransportKind.Game,PacketDirection.ClientToServer);
            frames.Clear();
            var claim=await handIn.HandleAsync(request,context,default);
            Check.True(claim.Outcome=="LocalQuestsCompleted",claim.ToString());
            Check.Equal((ushort)37,frames[0].Opcode);
            Check.Equal(5_317_313_722UL,BinaryPrimitives.ReadUInt64LittleEndian(frames[0].Body.AsSpan(1)));
            Check.Equal(325700UL,BinaryPrimitives.ReadUInt64LittleEndian(frames[0].Body.AsSpan(63)));
            Check.Equal((ushort)34,frames[1].Opcode);
            Check.True(frames[1].Body.SequenceEqual(LocalQuestsPackets.Completed(62,10086)));
            Check.Equal((ushort)1337,frames[^1].Opcode);
            Check.Equal(12_331_804UL,BinaryPrimitives.ReadUInt64LittleEndian(frames[^1].Body.AsSpan(30)));
            frames.Clear();
            await handIn.HandleAsync(request,context,default);
            Check.True(frames.All(frame=>frame.Opcode is not (37 or 1337)));
            Check.Equal(12_331_804UL,live.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.ExperienceBalance.Proficiency);

            // 满级角色的累计经验达到面板上限时，进城和奖励刷新都不能弹出胶囊公告。
            Sql(session,"UPDATE native_adventure_growth_capsule SET experience=116914950");
            frames.Clear();
            var (full,_)=await LocalAdventureModule.Bootstrap(context,default);
            Sql(session,"UPDATE native_adventure_growth_capsule SET experience=119643749");
            var capped=await LocalAdventureModule.AfterRewardAsync(context,restored,default);
            Check.True(frames.Count==0);
            Check.Equal(116914950UL,BinaryPrimitives.ReadUInt64LittleEndian(full.AsSpan(7442)));
            Check.Bytes(full[7442..7454],capped![30..42]);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
