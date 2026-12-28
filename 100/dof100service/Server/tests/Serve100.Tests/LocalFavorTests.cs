using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalFavorTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("C806 native favor tables, account-shared crystals, quota, day, dye, challenges and rollback",Transaction);
    }
    private sealed record Reselect(LocalChannelState Channel):SessionCommand,IModuleOutcome
    {
        public string Status=>"Reselected";
        public System.Collections.Immutable.ImmutableArray<IModuleState> StateChanges=>[Channel];
    }
    private sealed class SelectionExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Reselect selected?ValueTask.FromResult(new CommandEffect("Select",selected)):inner.ExecuteAsync(command,context,token);
    }
    private sealed class Selection:IFrameHandler
    {
        public bool Accepted;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(!Accepted)return new("LocalEntrySelectionRejected");
            var channel=context.Session.Snapshot.Get<LocalChannelState>()!;
            await context.Session.SubmitAsync(new Reselect(channel with {SelectionGeneration=channel.SelectionGeneration+1}),token);
            return new("LocalEntrySelected");
        }
    }
    private static async Task Transaction()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var rules=LocalFavorCatalog.Load(provider);
        var towns=new LocalTownRoutes(provider);towns.Prepare();
        Check.Equal(22,rules.Challenges.Length);Check.Equal(48,rules.Palette.Count);
        Check.Equal(45u,rules.Npcs[100000374].Owner);Check.Equal(3u,rules.Npcs[3].Owner);
        Check.Equal(100u,rules.Gifts[(0,3033)].Cost);Check.Equal((byte)5,rules.Limit);Check.Equal((byte)20,rules.MinLevel);
        Check.Throws<ProtocolException>(()=>LocalFavorPackets.Read([0,3,0,0,0,0,107,1]));
        Check.Throws<ProtocolException>(()=>LocalFavorPackets.Read([1,3,0,0,0,2,0,1]));
        Check.Bytes([0],LocalFavorPackets.List([]));
        await using var f=await ActivityFixture.New("npcfavor",(store,inner,clock)=>
            new LocalFavorExecutor(store,new(()=>rules),towns,new SelectionExecutor(new LocalAdventureExecutor(store,
                AdventureStoreTests.Rules with {Challenges=[new(77,4001,4,1)]},inner,()=>clock.Now)),clock,n=>n-1));
        var actor=f.Account.Selected! with {Town=39,Area=0,X=2000,Y=240,Revision=f.Account.Selected!.Revision+1};
        using(var move=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=actor,Characters=[actor]},false,default))
        {move.Commit();await f.Reseed(move.Proposed);}
        var items=new ActivityFixture.Templates(_=>false);
        var seed=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(items.Get(3033)!,600,f.Time.Now),LocalGiftBoxRules.Grant(items.Get(10315250)!,3,f.Time.Now),
            LocalGiftBoxRules.Grant(items.Get(10310270)!,1,f.Time.Now));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=100},seed,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        var selection=new Selection();
        var routes=LocalFavorModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),selection)]).ToArray();
        var handler=routes.Single(x=>x.Key.Opcode==806).Value;
        async Task Select(bool accepted,byte[] expected)
        {
            f.Frames.Clear();selection.Accepted=accepted;
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,4,42,[0,0]),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await routes.Single(x=>x.Key.Opcode==4).Value.HandleAsync(packet,f.Context,default);
            Check.Equal(accepted?"LocalEntrySelected":"LocalEntrySelectionRejected",result.Outcome);
            if(!accepted){Check.Equal(0,f.Frames.Count);return;}
            Check.Equal((ushort)733,f.Frames.Single().Opcode);
            Check.Bytes(expected,f.Frames.Single().Body);
        }
        await Select(true,[0]);
        async Task Call(ushort seq,byte[] body,bool good)
        {
            f.Frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,806,seq,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,f.Context,default);
            Check.True(f.Frames[0].Body[0]==(good?1:0),$"seq={seq}: {result}");
        }
        LocalItemAsset Row(uint id)=>LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==id);
        byte[] Gift(uint id)=>new PacketWriter().U8(2).U32(3).U8(0).U16(Row(id).Slot).Bytes();
        byte[] cube=[0,3,0,0,0,36,107,1];
        await Call(1,[0,1,0,0,0,36,107,1],false);
        await Call(2,Gift(10310270),false);
        await Call(3,[1,3,0,0,0,1,1,5],false);
        await Call(4,cube,true);Check.Equal(500u,Row(3033).Count);
        Check.Bytes(LocalFavorPackets.Gift(0,3,600,600,1),f.Frames[0].Body);Check.Equal((ushort)14,f.Frames[1].Opcode);
        await Call(4,cube,false);Check.Equal(500u,Row(3033).Count);
        await Select(false,[]);
        await Call(4,cube,false);Check.Equal(500u,Row(3033).Count);
        await Select(true,[1,3,0,0,0,88,2,0,0,1,0]);
        await Call(4,cube,true);Check.Equal(400u,Row(3033).Count);
        for(ushort seq=6;seq<=8;seq++)await Call(seq,cube,true);
        await Call(9,cube,false);Check.Bytes(LocalEntryPackets.Failure(102),f.Frames[0].Body);
        Check.Equal(100u,Row(3033).Count);
        f.Time.Now=new DateTimeOffset(2026,12,23,5,59,0,TimeSpan.FromHours(8));
        await Call(10,cube,false);
        f.Time.Now=f.Time.Now.AddMinutes(1);
        await Call(11,cube,true);Check.True(LocalItemRules.All(f.Assets).All(r=>r.Template.TemplateId!=3033));
        await Call(12,Gift(10315250),true);
        var notices=f.Frames.Where(x=>x.Opcode==1763).ToList();
        await Call(13,Gift(10315250),true);
        notices.AddRange(f.Frames.Where(x=>x.Opcode==1763));
        Check.Bytes([5,1,0,0,2,0,0,3,0,0,4,1,0,77,0,1,0,0,0,1],notices.Single().Body[..20]);
        var snapshot=await f.Store.ReadFavorAsync(f.Account,true,default);
        Check.True(snapshot.Completed.Contains(77));Check.Equal(36600,snapshot.Rows.Single().Points);
        await Call(14,[1,3,0,0,0,2,1,5,3,47],true);
        await Call(15,[1,3,0,0,0,2,1,0,1,2],false);
        await Call(16,[1,3,0,0,0,1,0,48],false);
        await Call(17,[1,3,0,0,0,1,1,0],true);
        var reload=await f.Store.ReadFavorAsync(f.Account,true,default);
        Check.Bytes([0,0,0,47],reload.Rows.Single().Colors.ToArray());
        var plan=rules.Plan(f.Account,reload,new(18,3,2,Row(10315250).Slot),towns,f.Time.Now,n=>0);
        using(var rollback=await f.Store.PrepareFavorAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(36600,(await f.Store.ReadFavorAsync(f.Account,false,default)).Rows.Single().Points);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Call(19,Gift(10315250),true);
        var final=(await f.Store.ReadFavorAsync(f.Account,false,default)).Rows.Single();
        Check.Equal(40000,final.Points);Check.Equal((byte)4,final.Given);Check.Equal(1u,Row(10310270).Count);
        await Select(true,[1,3,0,0,0,64,156,0,0,4,1,3,47]);
        Check.Bytes([1,3,0,0,0,64,156,0,0,4,1,3,47],LocalFavorPackets.List([(3,final.Points,final.Given,final.Colors.ToArray())]));
    }
}
