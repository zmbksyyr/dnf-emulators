using System.Text.Json;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AvatarPresetTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Avatar presets native list update rename swap and strict extents",Wire);
        yield return ("Avatar presets exact UID wear rollback stale owner and cold reload",Storage);
        yield return ("Avatar presets stale references expiry clone aura full bag and locks",Rules);
        yield return ("Avatar presets C19 projection, rename, switch and replay",Routes);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Avatar presets actual PVF C507 expansion cooldown purchase and cap",Expansion);
    }
    private static Task Wire()
    {
        var rename=Convert.FromHexString("0104000000D7B0B0E7");
        Check.Equal("装扮",LocalAvatarPresetPackets.Read(1585,rename).Name);
        Check.Throws<ProtocolException>(()=>LocalAvatarPresetPackets.Read(1585,rename[..^1]));
        Check.Throws<ProtocolException>(()=>LocalAvatarPresetPackets.Read(1585,[1,1,0,0,0,0x81]));
        Check.Throws<ProtocolException>(()=>LocalAvatarPresetPackets.Read(1586,[1,0]));
        Check.Throws<ProtocolException>(()=>LocalAvatarPresetPackets.Read(1587,[1]));
        Check.Throws<ProtocolException>(()=>LocalAvatarPresetPackets.Read(1588,[]));
        Check.True(!LocalAvatarPresetRules.ValidName("123456789")&&!LocalAvatarPresetRules.ValidName("\n"));
        var page=new LocalAvatarPresetView(1,"装扮",[new LocalEquipmentView(4,320,1,3,new byte[119])
            {LinkedTemplateId=321,AvatarColors=[5,0,6,0],AvatarSockets=[1,0,8,0,0,0]}]);
        var body=LocalAvatarPresetPackets.Update(page);
        Check.Equal(rename.Length+1+47,body.Length);
        Check.Bytes(rename,body[..rename.Length]);
        Check.Bytes(Convert.FromHexString("010440010000410100000500060041010000010008000000"),body[rename.Length..(rename.Length+24)]);
        Check.True(body[(rename.Length+24)..].All(x=>x==0));
        Check.Bytes([1,2,..body,0,0,0,0,0,0],LocalAvatarPresetPackets.List(1,[page,new(0,"",[])]));
        return Task.CompletedTask;
    }
    private static LocalSpecialAssetGrant Grant(uint id)=>new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,id:id),
        new(1234567,37),new byte[153].ToImmutableArray(),Avatar:new(Guid.Empty,[],[],0));
    private static LocalAvatarPresetPlan Apply(LocalAccountSnapshot account,LocalAssetsSnapshot before,byte id)
        =>LocalAvatarPresetRules.Plan(account,before,new(1,LocalAvatarPresetAction.Apply,id),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),true,_=>null);
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("preset");
        var c=f.Account.Selected!;
        await f.Save(c with {Gameplay=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,[Grant(601),Grant(601)])});
        var incoming=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Slot==1);
        var move=LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected.Gameplay,new(3,1,1,601,1,3,0,0,0,uint.MaxValue,0,0));
        await f.Save(f.Account.Selected with {Gameplay=move.Next});
        var plan=Apply(f.Account,f.Assets,1);
        var facts=f.Facts();
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Save(plan.Character));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{
            using var write=await f.Store.PrepareAvatarPresetAsync(f.Account,f.Assets,plan with {Character=f.Account.Selected!},default);
        });
        f.Sql("CREATE TRIGGER preset_abort BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'preset'); END;");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{
            using var write=await f.Store.PrepareAvatarPresetAsync(f.Account,f.Assets,plan,default);
            write.Commit();
        });
        Check.Equal(facts,f.Facts());
        f.Sql("DROP TRIGGER preset_abort;");
        async Task Save(LocalAvatarPresetPlan change)
        {
            using var write=await f.Store.PrepareAvatarPresetAsync(f.Account,f.Assets,change,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await Save(plan);
        var old=f.Account;
        await f.Reconnect(Guid.NewGuid());
        var restored=LocalAvatarPresetRules.Read(f.Account.Selected!.Gameplay);
        Check.Equal((byte)1,restored.Active);
        Check.Equal(incoming.InstanceId,restored.Pages[0].Pieces.Single().InstanceId);
        var copy=JsonSerializer.Deserialize<LocalAvatarPresets>(JsonSerializer.Serialize(restored))!;
        Check.True(LocalAvatarPresetRules.Same(copy,restored));
        Check.True(!LocalAvatarPresetRules.Same(copy with {CooldownUntil=1},restored));
        Check.True(!LocalAvatarPresetRules.Same(copy with {Pages=copy.Pages.Reverse().ToImmutableArray()},restored));
        await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {AvatarPresets=copy}});
        await Save(Apply(f.Account,f.Assets,0));
        await f.Reconnect(Guid.NewGuid());
        var row=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3);
        Check.True(LocalSpecialAssetsRules.Same(incoming with {Location=3,Slot=0},row));
        var stale=await new LocalAvatarPresetExecutor(f.Store,_=>null,new FoundationExecutor())
            .ExecuteAsync(new LocalAvatarPresetCommand(5,LocalAvatarPresetAction.Apply,1),f.Context(old),default);
        Check.Equal(LocalAvatarPresetStatus.LeaseLost,((LocalAvatarPresetOutcome)stale.Outcome!).Result);
    }
    private static async Task Rules()
    {
        var f=await QuestCinematicTests.Fixture.Create("presetrules");
        LocalSpecialAsset Asset(ushort slot,uint id)=>SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,slot,id) with
            {Avatar=new(Guid.NewGuid(),[1,2,3],[4,0,0,0],0)};
        var worn=Asset(0,600) with {Location=3};
        var bag=Asset(0,601);
        var look=Asset(1,602);
        var full=Enumerable.Range(1,119).Select(i=>Asset((ushort)i,(uint)(700+i))).ToArray();
        LocalAvatarPresetPlan Try(LocalAvatarPresetPiece[] pieces,params LocalSpecialAsset[] rows)
        {
            var profile=f.Account.Selected!.Gameplay with {SpecialAssets=new([..rows]),AvatarPresets=new(0,[new(0,"",[]),new(1,"",[ ..pieces])])};
            return Apply(f.Account with {Selected=f.Account.Selected with {Gameplay=profile}},f.Assets,1);
        }
        LocalAvatarPresetPiece target=new(0,bag.InstanceId,null);
        var stale=Try([target],worn,Asset(0,601));
        Check.True(stale.Trimmed&&stale.Character.Gameplay.AvatarPresets!.Pages[1].Pieces.IsEmpty);
        Check.Equal(worn.InstanceId,stale.Character.Gameplay.SpecialAssets.Items.Single(i=>i.Location==3).InstanceId);
        Check.True(Try([target],worn,bag with {Attributes=bag.Attributes with {ExpiresAt=1}}).Trimmed);
        Check.Throws<InvalidDataException>(()=>Try([target],worn,bag with {Attributes=bag.Attributes with {Locked=true}}));
        Check.Throws<InvalidDataException>(()=>Try([target],worn with {Attributes=worn.Attributes with {Locked=true}},bag));
        Check.Throws<InvalidDataException>(()=>Try([], [worn,bag,..full]));
        var switched=Try([target],[worn,bag,..full]);
        Check.Equal(bag.InstanceId,switched.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).InstanceId);
        var clone=bag with {Avatar=bag.Avatar! with {Option=602}};
        var changed=Try([target with {AppearanceId=look.InstanceId}],worn,clone,look);
        Check.Equal(602u,changed.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3).Avatar!.Option);
        Check.True(Try([target with {AppearanceId=look.InstanceId}],worn,clone).Trimmed);
        var aura=bag with {Template=bag.Template with {WornSlot=9}};
        Check.Throws<InvalidDataException>(()=>Try([target with {Slot=11}],worn,aura));
    }

    private sealed class Other:IFrameHandler
    {
        public int Calls;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new RouteResult("Other"));}
    }
    private static async Task Call(ActivityFixture f,RouteRegistry routes,ushort opcode,ushort seq,byte[] body)
    {
        f.Frames.Clear();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
        Check.True(routes.TryGet(packet.Key,out var handler));
        await handler.HandleAsync(packet,f.Context,default);
    }
    private static async Task Routes()
    {
        await using var f=await ActivityFixture.New("presetroute",(store,inner,clock)=>
            new LocalAvatarPresetExecutor(store,_=>null,new LocalSpecialAssetsExecutor(store,inner)));
        var c=f.Account.Selected!;
        var created=c with {Gameplay=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,[Grant(600)])};
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,created,f.Assets,default))
        {save.Commit();await f.Reseed(save.ProposedAccount);}
        var routes=new RouteRegistry(LocalAvatarPresetModule.Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes([]))));
        var move=new PacketWriter().U8(1).U16(0).U32(600).U32(1).U8(3).U16(0).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        await Call(f,routes,19,10,move);
        Check.Equal((ushort)1587,f.Frames.Last().Opcode);
        Check.Equal(53,f.Frames.Last().Body.Length);
        await Call(f,routes,1587,11,[1,0]);
        Check.Bytes([1,1,0],f.Frames[0].Body);
        await Call(f,routes,1585,12,[0,1,0,0,0,65]);
        Check.Equal("A",LocalAvatarPresetRules.Read(f.Account.Selected!.Gameplay).Pages[1].Name);
        long revision=f.Assets.Revision;
        await Call(f,routes,1587,11,[1,0]);
        Check.Equal(revision,f.Assets.Revision);Check.Equal((byte)0,f.Frames[0].Body[0]);
        await Call(f,routes,1586,13,[1]);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{1586,2,13,14,2,1585}));
        Check.Bytes([1,1],f.Frames[0].Body);
        Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.All(x=>x.Location!=3));
        await Call(f,routes,1586,14,[0]);
        Check.Equal(600u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==3&&x.Avatar!=null).Template.TemplateId);
        await Call(f,routes,1586,15,[2]);
        Check.Bytes([0,3,0],f.Frames[0].Body);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{1586,1585,LocalServerNoticePackets.Opcode}));
    }

    private static async Task Expansion()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(pvf);
        const uint id=LocalAvatarPresetRules.TicketId;
        Check.Equal(new LocalAvatarPresetTicket(5000),items.GetAvatarPresetTicket(id)!);
        Check.True(items.GetAvatarPresetTicket(7454)==null);
        items.Prepare([id]);
        var t=items.Get(id)??throw new InvalidDataException("No expansion ticket template");
        await using var f=await ActivityFixture.New("presetexpand",(store,inner,clock)=>
            new LocalAvatarPresetExecutor(store,items.GetAvatarPresetTicket,inner,()=>clock.Now.ToUnixTimeMilliseconds()));
        LocalAvatarPresetRules.RequirePurchase(f.Account.Selected!,f.Assets,4);
        Check.Throws<InvalidDataException>(()=>LocalAvatarPresetRules.RequirePurchase(f.Account.Selected!,f.Assets,5));
        var plan=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(t,5,f.Time.Now)]);
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,default))
        {save.Commit();await f.Reseed(save.ProposedAccount);}
        Check.Throws<InvalidDataException>(()=>LocalAvatarPresetRules.RequirePurchase(f.Account.Selected!,f.Assets,1));
        var other=new Other();
        var routes=new RouteRegistry(LocalAvatarPresetModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),other)]));
        long Count()=>LocalItemRules.All(f.Assets).Where(x=>x.Template.TemplateId==id).Sum(x=>(long)x.Count);
        byte[] Body(uint action=220,uint reserved=0)=>new PacketWriter()
            .U16(LocalItemRules.All(f.Assets).First(x=>x.Template.TemplateId==id).Slot).U8(0).U32(reserved).U32(action).U32(0).U32(0).Bytes();
        await Call(f,routes,507,20,Body(294));Check.Equal(1,other.Calls);
        await Call(f,routes,507,21,Body(reserved:1));Check.Equal(5L,Count());
        var original=Body();
        await Call(f,routes,507,22,original);
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{1585,507,14}));
        Check.Equal((byte)3,f.Frames[0].Body[1]);Check.Equal(4L,Count());
        await Call(f,routes,507,23,Body());Check.Equal(4L,Count());
        f.Time.Now=f.Time.Now.AddSeconds(5);
        await Call(f,routes,507,22,original);Check.Equal(4L,Count());
        for(ushort seq=24;seq<27;seq++)
        {
            await Call(f,routes,507,seq,Body());
            Check.Equal((byte)1,f.Frames.Single(x=>x.Opcode==507).Body[0]);
            f.Time.Now=f.Time.Now.AddSeconds(5);
        }
        Check.Equal(6,LocalAvatarPresetRules.Read(f.Account.Selected!.Gameplay).Pages.Length);
        await Call(f,routes,507,27,Body());Check.Equal(1L,Count());
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
}
