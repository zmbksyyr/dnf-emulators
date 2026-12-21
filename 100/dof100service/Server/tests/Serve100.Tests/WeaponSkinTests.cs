using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class WeaponSkinTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Linus weapon skin C1591 C507 C1565 handlers debit once and cold restore both recipes",RoundTrip);
        yield return("Linus weapon skin locked stale incompatible full invalid and rolled back plans preserve equipment",Safety);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Linus weapon skin actual PVF recipes mould result action and complete wardrobe transaction",Actual);
    }

    private static LocalWeaponSkinDefinition Sample(uint recipe)
    {
        LocalItemTemplate Item(uint id,ushort first,uint limit)=>new(id,LocalItemKind.Stackable,first,(ushort)(first+55),
            ushort.MaxValue,limit,0,1,ushort.MaxValue,new('A',64)){WeaponQualification=LocalWeaponQualification.None};
        var weapon=new LocalItemTemplate(27000,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)){WeaponQualification=LocalWeaponQualification.None};
        return new(weapon,new(recipe,Item(recipe==1?490704427u:490704411u,121,uint.MaxValue),Item(recipe==1?490012391u:10308800u,65,1)));
    }
    private static async Task<QuestCinematicTests.Fixture> Seed(LocalWeaponSkinDefinition input)
    {
        var f=await QuestCinematicTests.Fixture.Create("weapon-skin");
        await f.Position(38,0,1227,164);
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(input.Weapon,1,new(10,0)),
            new LocalAssetGrant(input.Recipe!.Mould,2,new(0,0)));
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return f;
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"SkinBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SkinBoot"}?ValueTask.FromResult(new CommandEffect("SkinBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);
    }
    private sealed class UnexpectedUse:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Weapon skin use fell through to an unrelated handler");
    }

    private static async Task RoundTrip()
    {
        foreach(uint recipe in new uint[]{1,2})await Run(Sample(recipe),(weapon,r)=>Sample(r) with {Weapon=Sample(r).Weapon with {TemplateId=weapon}});
    }
    private static async Task Actual()
    {
        var root=Path.Combine(Program.Root,"Data","Pvf");
        using var provider=new PvfResourceProvider(Path.Combine(root,"Script.pvf"),Path.Combine(root,"Client100Profile.json"));
        var carrying=new LocalPlayerMailPolicy(provider,new LocalPvfItemTemplates(provider));
        var catalog=new LocalWeaponSkinCatalog(provider,carrying);
        Check.Throws<InvalidDataException>(()=>catalog.Prepare(490704427,1));
        foreach(uint recipe in new uint[]{1,2})
        {
            var input=catalog.Prepare(27000,recipe);
            Check.Equal(0L,carrying.ItemWeight(input.Recipe!.Product.TemplateId));
            await Run(input,catalog.Prepare);
        }
    }
    private static async Task Run(LocalWeaponSkinDefinition definition,Func<uint,uint,LocalWeaponSkinDefinition> prepare)
    {
        var f=await Seed(definition);var recipe=definition.Recipe!;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalWeaponSkinExecutor(f.Store,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("SkinBoot"));
        var registry=new RouteRegistry(LocalWeaponSkinModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new UnexpectedUse())],prepare));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true};
        async Task Send(ushort op,ushort seq,byte[] body,bool success,params ushort[] notices)
        {
            frames.Clear();
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,seq,false,body,[]);
            Check.True(registry.TryGet(packet.Key,out var handler));
            var result=await handler.HandleAsync(packet,context,default);
            Check.Equal(1+notices.Length,frames.Count);Check.Equal(op,frames[0].Opcode);
            Check.True(frames[0].Class==1&&frames[0].Body[0]==(success?1:0),result.Detail??result.Outcome);
            Check.True(frames.Skip(1).All(p=>p.Class==0)&&frames.Skip(1).Select(p=>p.Opcode).SequenceEqual(notices));
            f.Sync(owner);
        }
        byte[] make=new PacketWriter().U8(4).U32(recipe.Id).U8(0).U16(9).Bytes();
        await Send(1591,1,make,true,13);
        var item=f.Assets.Items.Single(x=>x.Template.TemplateId==recipe.Product.TemplateId);
        Check.Equal(27000u,LocalWeaponSkinRules.Appearance(item));Check.Equal((ushort)65,item.Slot);
        Check.True(f.Assets.Weapons.IsEmpty&&item.InstanceId!=Guid.Empty);
        Check.Equal(1u,f.Assets.Items.Single(x=>x.Template.TemplateId==recipe.Mould.TemplateId).Count);
        Check.Bytes(LocalAssetsModule.BagPacket(f.Assets),frames[1].Body);
        var cargo=f.Assets with {AccountCargoCapacity=2};
        var toCargo=new LocalAssetMove(10,0,item.Slot,item.Template.TemplateId,1,12,ushort.MaxValue,0,0,uint.MaxValue,0,0);
        if(recipe.Id==2)Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(f.Account,cargo,toCargo));
        else
        {
            var moved=LocalAssetsRules.PlanContainerMove(f.Account,cargo,toCargo).Next.Items.Single(x=>x.Location==12);
            Check.Equal(item.InstanceId,moved.InstanceId);Check.Equal(27000u,LocalWeaponSkinRules.Appearance(moved));
        }
        var current=f.Account.Selected!;
        var owned=current with {Gameplay=current.Gameplay with {WeaponSkins=new([27000],0)}};
        Check.Throws<InvalidDataException>(()=>LocalWeaponSkinRules.Plan(f.Account with {Selected=owned,Characters=[owned]},f.Assets,
            new(42,LocalWeaponSkinAction.Unlock,item.Slot,item.InstanceId,27000,definition)));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(f.Account,f.Assets,owned,f.Assets));
        string saved=f.Facts();await Send(1591,1,make,false);Check.Equal(saved,f.Facts());
        byte[] Select(uint id)=>new PacketWriter().U32(4).U32(id).Raw(new byte[36]).Bytes();
        await Send(1565,2,Select(27000),false);Check.Equal(saved,f.Facts());
        byte[] use=new PacketWriter().U16(item.Slot).U8(0).U32(0).U32(203).U32(0).U32(0).Bytes();
        await Send(507,3,use,true,13,1545,1546);
        Check.Bytes(Convert.FromHexString("040100786900000000"),frames[2].Body);
        Check.True(!f.Assets.Items.Any(row=>row.InstanceId==item.InstanceId));
        saved=f.Facts();await Send(507,3,use,false);Check.Equal(saved,f.Facts());
        async Task SelectInTown(ushort sequence,uint weapon)
        {
            await Send(1565,sequence,Select(weapon),true,1546,2);
            Check.Bytes(Convert.FromHexString(weapon==0?"0400000000":"0478690000"),frames[1].Body);
            var appearance=frames[2].Body;
            Check.Equal(sequence,frames[2].Sequence);
            Check.Equal((byte)0,appearance[0]);
            Check.Equal((byte)19,appearance[4]);
            Check.Equal(weapon,BinaryPrimitives.ReadUInt32LittleEndian(appearance.AsSpan(5+120)));
            Check.Equal(f.Account.Selected!.Id,BinaryPrimitives.ReadUInt16LittleEndian(appearance.AsSpan(5+140)));
        }
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await SelectInTown(4,27000);
            saved=f.Facts();await Send(1565,5,Select(0)[..^1],false);Check.Equal(saved,f.Facts());
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("SkinBoot"));
            var state=f.Account.Selected!.Gameplay.WeaponSkins!;
            Check.True(state.Owned.SequenceEqual(new uint[]{27000})&&state.Selected==27000);
            Check.True(f.Assets.Weapons.IsEmpty&&f.Assets.Items.Single().Count==1);
            await SelectInTown(6,0);
        }
        finally{NativeGameCodec.Enabled=previous;}
        await f.Reconnect(Guid.NewGuid());Check.Equal(0u,f.Account.Selected!.Gameplay.WeaponSkins!.Selected);
    }

    private static async Task Safety()
    {
        var definition=Sample(2);var f=await Seed(definition);var weapon=LocalItemRules.All(f.Assets).Single(x=>x.Template.Kind==LocalItemKind.Weapon);
        var command=new LocalWeaponSkinCommand(1,LocalWeaponSkinAction.Make,9,weapon.InstanceId,27000,definition);
        string saved=f.Facts();
        void Reject(LocalAssetsSnapshot before,LocalWeaponSkinCommand request)=>Check.Throws<InvalidDataException>(()=>LocalWeaponSkinRules.Plan(f.Account,before,request));
        foreach(var attributes in new[]{weapon.Attributes with {Locked=true},weapon.Attributes with {DisjointRestricted=true},weapon.Attributes with {ExpiresAt=1}})
            Reject(LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row==weapon?row with {Attributes=attributes}:row)),command);
        Reject(f.Assets,command with {Source=Guid.NewGuid()});
        Reject(f.Assets,command with {Definition=definition with {Weapon=definition.Weapon with {UsableJobs=2}}});
        Reject(LocalItemRules.WithItems(f.Assets,[weapon]),command);
        var filler=definition.Recipe!.Product with {TemplateId=45678};
        var full=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Concat(Enumerable.Range(65,32)
            .Select(i=>new LocalItemAsset(Guid.NewGuid(),filler,1,0,(ushort)i,new(0,0),new byte[119].ToImmutableArray(),[]))));
        Reject(full,command);
        var plan=LocalWeaponSkinRules.Plan(f.Account,f.Assets,command);
        var forged=plan with {Assets=plan.Assets with {Items=plan.Assets.Items.Where(x=>x.InstanceId!=Guid.Empty).ToImmutableArray()}};
        Check.Throws<InvalidDataException>(()=>LocalWeaponSkinRules.ValidatePlan(f.Account,f.Assets,forged));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(f.Account,f.Assets,plan.Character,plan.Assets));
        using(var write=await f.Store.PrepareWeaponSkinAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(saved,f.Facts());await f.Reconnect(Guid.NewGuid());Check.True(f.Assets.Weapons.Single().Weapon.InstanceId==weapon.InstanceId);
        Check.Equal(2u,f.Assets.Items.Single().Count);
    }
}
