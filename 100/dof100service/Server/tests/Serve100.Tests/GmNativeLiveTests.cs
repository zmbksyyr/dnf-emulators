using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class GmNativeLiveTests
{
    private sealed record Scene(LocalDungeonState Run):SessionCommand,IModuleOutcome
    {
        public string Status=>"Enter";
        public ImmutableArray<IModuleState> StateChanges=>[Run];
    }
    private sealed class SceneExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Scene scene?ValueTask.FromResult(new CommandEffect("Enter",scene)):inner.ExecuteAsync(command,context,token);
    }
    internal static async Task Run()
    {
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        var skills=new LocalGameplayRulesTests.SkillsCatalog();
        var templates=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("gm-live-edit",(store,inner,clock)=>
            new LocalGmExecutor(store,quests,_=>null,new([]),
                new LocalWeeklyMissionExecutor(store,store,templates,
                    new LocalPeriodConnectionExecutor(store,store,templates,new SceneExecutor(inner),clock.GetUtcNow),clock.GetUtcNow)));
        using var gm=new LocalGmOperatorService(Program.Work,new([]),NullLogger<LocalGmOperatorService>.Instance,route:_=>f.Context);
        gm.Register(f.Session);
        var run=new LocalDungeonState(f.Session.Id,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[]){RunId=Guid.NewGuid()};
        await f.Session.SubmitAsync(new Scene(run));
        Check.True(!LocalAssetsRules.CanMove(f.Account,run));
        var raid=new LocalRaidState(0,new(6,"test",0,0,0,1)){Timer=new(0,0,1)};
        var current=f.Session.Snapshot with {Modules=f.Session.Snapshot.Modules!.SetItem(typeof(LocalRaidState),raid)};
        Check.True(LocalEntryQuotas.Busy(current,key=>key=="raid:siroco")!=null);
        Check.True(LocalEntryQuotas.Busy(current,key=>key is "raid:prey" or "weekly:hope")==null);
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            async Task Edit(int type,bool open,ushort expected)
            {
                f.Frames.Clear();
                var body=open?JsonSerializer.SerializeToElement(new {type,days=1}):JsonSerializer.SerializeToElement(new {type,until=0});
                var outcome=await gm.EditLiveAsync("local",f.Store,
                    (db,tx)=>GmNativeCharacter.Handle(db,tx,1,1,"premium",body),null,default,premiumSkills:skills);
                Check.True(outcome is {Error:null,Previous:not null});
                Check.True(await gm.ProjectLiveEditAsync(outcome!,new HashSet<string>{"premium"},quests,null,f.Store));
                Check.True(f.Frames.Any(frame=>frame.Opcode==expected),$"契约 {type} 缺少 {expected}");
                Check.Equal(run,f.Session.Snapshot.Get<LocalDungeonState>()!);
                Check.True(f.Assets.Current(f.Account));
                Check.Equal(f.Account.Premium,f.Assets.Premium);
                var cold=await f.Store.ReadAssetsAsync(f.Account,default);
                Check.Equal(cold.Premium.BlackDiamondExpiresAt,f.Account.Premium.BlackDiamondExpiresAt);
            }
            await Edit(56,true,36);
            Check.Equal((ushort)188,f.Account.Selected!.Gameplay.Progression.FatigueLimit);
            Check.Equal((ushort)188,BinaryPrimitives.ReadUInt16LittleEndian(f.Frames.Single(p=>p.Opcode==36).Body.AsSpan(2)));
            Check.True(f.Frames.Any(p=>p.Opcode==1755));
            await Edit(84,true,1755);
            Check.Equal(125u,LocalPremiumRules.DungeonExperience(f.Account.Premium,100,DateTimeOffset.UtcNow));
            await Edit(131,true,LocalPrivilegePackets.PanelOpcode);
            await Edit(131,false,LocalPrivilegePackets.PanelOpcode);
            await Edit(254,true,897);
            await Edit(254,false,897);
            await Edit(56,false,66);
            Check.Equal((ushort)156,f.Account.Selected!.Gameplay.Progression.FatigueLimit);
            Check.Bytes(LocalPremiumPackets.Status(56,0),f.Frames.Single(p=>p.Opcode==66).Body);
            f.Frames.Clear();
            f.Time.Now=DateTimeOffset.UtcNow;
            var actor=f.Account.Selected!;
            var topics=new HashSet<string>{"weekly_mission","period_connection","talisman","weiyang"};
            var update=await gm.EditLiveAsync("local",f.Store,(db,tx)=>
            {
                var state=SqliteStateStore.WeeklyForEdit(db,tx,1,f.Time.Now);
                SqliteStateStore.SetWeeklyBindings(db,tx,1,state with {Claimers=[new(actor.Id,actor.Name,0)]});
                var data=JsonSerializer.SerializeToElement(new {accountId="1",eventId=387});
                return GmNativeGlobal.Handle(db,tx,1,"event-center/activities/reset",data,new(),null,f.Store.RebaseOnlineTime);
            },null,default,topics:topics);
            Check.True(update is {Talismans:not null,Weiyang:not null});
            Check.True(f.Session.Snapshot.Get<LocalTalismanState>()!.Current(f.Account));
            Check.True(await gm.ProjectLiveEditAsync(update!,topics,quests,null,f.Store));
            var weekly=await f.Store.ReadWeeklyMissionAsync(f.Account,default);
            Check.Equal(actor.Id,weekly.Claimers.Single().Character);
            Check.Bytes(LocalWeeklyMissionModule.State(weekly,f.Account),f.Frames.Single(p=>p.Opcode==LocalWeeklyMissionPackets.StateOpcode).Body);
            Check.True(f.Frames.Any(p=>p.Opcode==13&&p.Body.SequenceEqual(LocalTalismanModule.Inventory(update!.Talismans!))));
            Check.True(f.Frames.Any(p=>p.Opcode==LocalPeriodConnectionModule.StateOpcode));
            Check.True(!f.Frames.Any(p=>p.Opcode==2));
            f.Time.Now=f.Time.Now.AddSeconds(17);
            Check.Equal(17L,(await f.Store.ReadPeriodConnectionAsync(f.Account,default)).OnlineSeconds);
            var clear=await gm.EditLiveAsync("local",f.Store,(db,tx)=>
            {
                const string action="accounts/weekly-bindings";
                var current=JsonSerializer.SerializeToElement(GmNativeGlobal.Handle(db,tx,1,action,null,new(),null));
                Check.Equal(1,current.GetProperty("bindings").GetArrayLength());
                var body=JsonSerializer.SerializeToElement(new {revision=current.GetProperty("revision").GetString(),characters=Array.Empty<long>()});
                return GmNativeGlobal.Handle(db,tx,1,action,body,new(),null);
            },null,default);
            Check.True(clear is {Error:null});
            Check.True((await f.Store.ReadWeeklyMissionAsync(f.Account,default)).Claimers.IsEmpty);
        }
        finally{NativeGameCodec.Enabled=native;}
        await f.Store.ReleaseOwnerAsync(f.Session.Id,default);
        await f.Store.EditOfflinePlayersAsync((db,tx)=>GmNativeCharacter.Handle(db,tx,1,1,"premium",
            JsonSerializer.SerializeToElement(new {type=56,days=1})),default,"local",premiumSkills:skills);
        using var next=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default);
        Check.Equal((ushort)188,next.Proposed.Characters.Single().Gameplay.Progression.FatigueLimit);
        Check.True(next.Proposed.Premium.BlackDiamondExpiresAt>0);
    }
}
