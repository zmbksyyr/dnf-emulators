using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalSewingTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV427 actual PVF C208 sewing box avatar split threads replay and cold restore",Open);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SewingBoot"}?ValueTask.FromResult(new CommandEffect("SewingBoot",new Boot(f.Account,f.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private static async Task Open()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalSewingCatalog(provider);
        Check.True(catalog.Groups.Select(g=>g.Weight).SequenceEqual([1500,4000,30000,64500]));
        Check.True(catalog.Groups.Select(g=>g.Avatar).SequenceEqual([false,false,true,true]));
        var now=DateTimeOffset.UtcNow;
        foreach(var group in catalog.Groups)
        {
            if(!group.Avatar)
                foreach(var prize in group.Items)
                    Check.Equal(prize.Id,LocalGiftBoxRules.Grant(catalog.Box(prize.Id),1,now).Template.TemplateId);
            else foreach(var prize in new[]{group.Items[0],group.Items[^1]})
            {
                var product=catalog.Avatar(prize.Id);
                Check.Equal(prize.Id,LocalGiftSpecialRewards.Create(product,LocalGiftSpecialRewards.DefaultAbility(product),now).Template.TemplateId);
            }
        }
        var f=await QuestCinematicTests.Fixture.Create("sewing");
        var machine=catalog.Box(LocalSewingRules.Machine);
        var thread=catalog.Box(LocalSewingRules.Thread);
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(machine,2,now),
            LocalGiftBoxRules.Grant(thread,4,now)],new());
        var line=seeded.Items.Single(x=>x.Template.TemplateId==LocalSewingRules.Thread);
        seeded=seeded with {Items=seeded.Items.Replace(line,line with {Count=3}).Add(line with {Slot=(ushort)(line.Slot+1),Count=1})};
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        var source=f.Assets.Items.First(x=>x.Template.TemplateId==LocalSewingRules.Machine);
        var request=new LocalSewingCommand(12,0,source.Slot,(ushort)(line.Slot+1));
        var invalid=f.Assets with {Items=f.Assets.Items.Replace(source,source with {Attributes=source.Attributes with {Locked=true}})};
        Check.Throws<InvalidDataException>(()=>LocalSewingRules.Plan(f.Account,invalid,request,catalog,now,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalSewingRules.Plan(f.Account,f.Assets,request with {Thread=ushort.MaxValue},catalog,now,_=>0));
        var planned=LocalSewingRules.Plan(f.Account,f.Assets,request,catalog,now,_=>0);
        using(var aborted=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,planned.Character,planned.Assets,default)){}
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        var draws=new Queue<int>([0,0,5500,0]);
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalSewingExecutor(f.Store,catalog,new FoundationExecutor(),_=>draws.Dequeue())));
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("SewingBoot"));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalSewingModule.Routes().Single().Value;
        async Task Run(LocalSewingCommand cmd)
        {
            frames.Clear();
            var body=new PacketWriter().U8(cmd.Action).U16(cmd.Source).U16(cmd.Thread).Bytes();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,208,cmd.Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
        }
        await Run(request);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,208),(0,13),(0,13)}));
        Check.Equal(162,frames[0].Body.Length);
        Check.Equal(catalog.Groups[0].Items[0].Id,BitConverter.ToUInt32(frames[0].Body,11));
        var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(2u,saved.Items.Single(x=>x.Template.TemplateId==LocalSewingRules.Thread).Count);
        await Run(request);
        Check.Bytes([0,20,0],frames[0].Body);
        Check.True(LocalItemRules.SameAssets(saved,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        await Run(new(13,4,source.Slot,ushort.MaxValue));
        Check.Equal(catalog.Groups[2].Items[0].Id,BitConverter.ToUInt32(frames[0].Body,11));
        f.Sync(owner);
        await f.Reconnect(Guid.NewGuid());
        Check.True(!f.Assets.Items.Any(x=>x.Template.TemplateId is LocalSewingRules.Machine or LocalSewingRules.Thread));
        Check.Equal(catalog.Groups[2].Items[0].Id,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1).Template.TemplateId);
        Check.Equal(2,f.Assets.Receipts.Keys.Count(x=>x.StartsWith("event:427:",StringComparison.Ordinal)));
    }
}
