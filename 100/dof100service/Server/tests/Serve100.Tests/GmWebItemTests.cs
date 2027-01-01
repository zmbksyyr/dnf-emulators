using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class GmWebItemTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM web items use the town owner, persist upgrade and forge, and reject stale or conflicting edits",Online);
        yield return("GM graduation uses actual PVF cards and fences worn instance replay and revision",Graduation);
        yield return("GM web items fence a live login, delete offline and preserve exact receipts after reconnect",Offline);
        yield return("GM web items CRUD and atomic batch across bag personal cargo vault, plus rollback and replay",Storage);
        yield return("GM web items special avatar and pet creation, copy, edit and delete persist complete details",Special);
        yield return("GM web items HTTP native players query, add, edit, snapshot and deletion",()=>Native(false));
        yield return("GM web items actual PVF auto bag stacks shared cubes and generates amplified weapons",()=>Native(false,true));
        yield return("GM web items role transfer HTTP export, repeated overwrite, rollback, clone and password",()=>Native(true));
    }

    private sealed record Seed(LocalGmGameTests.Fixture Fixture):SessionCommand;
    private sealed class Bootstrap:ICommandExecutor
    {
        private ICommandExecutor? inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Seed seed)return inner!.ExecuteAsync(command,context,token);
            var f=seed.Fixture;
            inner=f.Executor();
            return ValueTask.FromResult(new CommandEffect("Seed",new LocalGmOutcome(LocalGmStatus.Granted,f.Account,f.Assets,Apply:true)));
        }
    }

    private static async Task<LocalGmGameTests.Fixture> New(string name,Guid? owner=null)
    {
        var f=await LocalGmGameTests.New(name,owner);
        foreach(string text in new[]{"//item 120","//item 110 7"})
            Check.Equal(LocalGmStatus.Granted,(await f.Gm(new(text,Guid.NewGuid().ToString("N")))).Result);
        Check.Equal(2,f.Assets.Items.Length);
        return f;
    }

    private static LocalGmItemTarget Target(LocalItemAsset item)=>new(item.Location,item.Slot,item.Template.TemplateId,item.InstanceId);
    private static async Task Graduation()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        var catalog=new LocalEquipmentCraftCatalog(pvf,items:items);
        var armor=new HashSet<uint>();
        for(byte mode=1;mode<=4;mode++)
        {
            foreach(ushort slot in LocalItemRules.OrdinaryWearSlots.Where(s=>s!=32))
            {
                var bead=catalog.FindEnchant(LocalGraduationEnchant.BeadFor(slot,mode));
                Check.True(bead is {CardTemplateId:>0,UpgradeLevels.Length:>0});
                if(slot==14)armor.Add(bead!.CardTemplateId);
            }
        }
        Check.Equal(4,armor.Count);
        const uint coat=100050927;
        items.Prepare([coat]);
        var gear=items.Get(coat)!;
        Check.Equal((ushort)14,gear.WornSlot);
        var f=await LocalGmGameTests.New("graduation");
        var seeded=LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(gear,1,new(123,gear.MaximumDurability)));
        await f.Save(f.Account.Selected! with {Level=100},seeded);
        var wear=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>
            row.Template.TemplateId==coat?row with {Location=3,Slot=14}:row));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,wear,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=f.Assets.Items.Single(row=>row.Template.TemplateId==coat);
        JsonElement Input(byte mode,byte list)=>JsonSerializer.SerializeToElement(new {action="graduate",graduationMode=mode,
            requestId=Guid.NewGuid(),revision=f.Assets.Revision,accountRevision=f.Assets.AccountRevision,
            items=new[]{new {listType=list,slot=14,expectedItemId=coat,instanceId=worn.InstanceId}}});
        Check.Throws<InvalidDataException>(()=>GmWebService.ParseInventoryEdit("local",f.Assets.CharacterId,Input(0,3)));
        Check.Throws<InvalidDataException>(()=>GmWebService.ParseInventoryEdit("local",f.Assets.CharacterId,Input(1,0)));
        var request=GmWebService.ParseInventoryEdit("local",f.Assets.CharacterId,Input(1,3));
        var preset=LocalGraduationEnchant.Prepare(catalog,request.Items,1);
        var rule=preset[coat];
        request=request with {Edit=request.Edit! with {Graduation=preset}};
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using var service=new LocalGmOperatorService(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor());
        var changed=await Confirm(service,request,default);
        var result=changed.Items.Single(row=>row.Template.TemplateId==coat);
        Check.Equal(worn.InstanceId,result.InstanceId);
        Check.Equal(rule.Bead.CardTemplateId,result.Attributes.Enchantment);
        Check.Equal(rule.Bead.UpgradeLevels.Max(),result.Attributes.EnchantUpgradeCount);
        Check.Equal(result.Attributes.EnchantUpgradeCount,result.Raw119[18]);
        Check.Equal(rule.Bead.CardTemplateId,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(result.Raw119.AsSpan(14,4)));
        Same(changed,await Confirm(service,request,default,LocalGmStatus.Replay));
        var rejected=await service.RunWebValueAsync(request with {OperationId=Guid.NewGuid()},default);
        Check.Equal(LocalGmStatus.Rejected,rejected.First.Result);
    }
    private static LocalGmItemCommand Upgrade(LocalAssetsSnapshot assets)=>new("local",assets.CharacterId,Guid.NewGuid(),
        assets.Revision,LocalGmItemAction.Upgrade,[Target(LocalItemRules.FromWeapon(assets.Weapons.Single()))],12,8);

    private static void Same(LocalAssetsSnapshot expected,LocalAssetsSnapshot actual)
    {
        Check.Equal(expected.Revision,actual.Revision);
        Check.True(LocalItemRules.SameAssets(expected,actual));
    }

    private static async Task<LocalAssetsSnapshot> Confirm(LocalGmOperatorService service,LocalGmItemCommand command,
        CancellationToken token,LocalGmStatus status=LocalGmStatus.Granted)
    {
        var (first,read)=await service.RunWebValueAsync(command,token);
        Check.True(first.Result==status,$"Expected {status}, received {first.Status} {first.Reason}");
        Check.True(read is {Result:LocalGmStatus.Replay,Assets:not null});
        var actual=read!.Assets!;
        Same(first.Assets!,actual);
        Check.Equal(command.Revision+1,actual.Receipts[command.Key].Revision);
        if(status==LocalGmStatus.Granted)Check.Equal(command.Revision+1,actual.Revision);
        return actual;
    }

    private static async Task Online()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        await using var owner=new GameSession(8,new Bootstrap());
        var f=await New("web-items-online",owner.Id);
        await owner.SubmitAsync(new Seed(f),token);
        // No offline executor here. Successful writes must use the registered owner.
        using var service=new LocalGmOperatorService(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);
        Check.True(service.IsCharacterOnline("local",f.Assets.CharacterId));
        async Task Verify(LocalAssetsSnapshot expected)
        {
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(owner.Id,account.OwnerGuid);
            Check.Equal(LocalEntryPhase.TownReady,account.Phase);
            Check.Equal(expected.CharacterId,account.Selected!.Id);
            var live=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(live.Current(account));
            Same(expected,live);
            Same(expected,await new SqliteStateStore(f.Path).ReadAssetsAsync(account,token));
        }
        async Task Reject(LocalGmItemCommand command,LocalGmStatus status=LocalGmStatus.Rejected)
        {
            var (first,read)=await service.RunWebValueAsync(command,token);
            Check.True(first.Result==status,$"Expected {status}, received {first.Status} {first.Reason}");
            Check.True(read is null);
        }

        var weapon=LocalItemRules.FromWeapon(f.Assets.Weapons.Single());
        Check.True(weapon.Attributes is {AmplificationType:0,AmplificationValue:0,InitialAmplification:false});
        var edit=Upgrade(f.Assets);
        await Reject(edit with {Forge=9});
        await Reject(edit with {Upgrade=32});
        await Reject(edit with {Items=[Target(f.Assets.Items[0])],Forge=0});
        await Verify(f.Assets);
        var upgraded=await Confirm(service,edit,token);
        var expected=weapon with {Attributes=weapon.Attributes with {Reinforcement=12,Forge=8},
            Raw119=weapon.Raw119.SetItem(10,12).SetItem(0x57,8)};
        Check.True(LocalItemRules.Same(expected,LocalItemRules.FromWeapon(upgraded.Weapons.Single())));
        Check.Equal(f.Assets.Receipts.Count+1,upgraded.Receipts.Count);
        Same(upgraded,await Confirm(service,edit,token,LocalGmStatus.Replay));
        await Reject(edit with {Upgrade=11}); // same operation ID, changed input
        await Reject(edit with {OperationId=Guid.NewGuid(),Upgrade=11}); // stale revision
        await Reject(Upgrade(upgraded),LocalGmStatus.Unchanged);
        await Verify(upgraded);

        var first=Target(upgraded.Items[0]);
        var second=Target(upgraded.Items[1]);
        var clear=new LocalGmItemCommand("local",upgraded.CharacterId,Guid.NewGuid(),upgraded.Revision,
            LocalGmItemAction.Clear,[first,second]);
        await Reject(clear with {Action=LocalGmItemAction.Delete});
        await Reject(clear with {Items=[first,first]});
        await Reject(clear with {Items=[first,second with {Slot=first.Slot}]});
        await Reject(clear with {Items=[first,second with {InstanceId=Guid.NewGuid()}]});
        await Reject(clear with {Items=[first,second with {Template=120}]});
        await Verify(upgraded); // A bad second target must never remove the first stack.
        var cleared=await Confirm(service,clear,token);
        Check.True(cleared.Items.IsEmpty);
        Check.True(LocalItemRules.Same(expected,LocalItemRules.FromWeapon(cleared.Weapons.Single())));
        Check.Equal(upgraded.Receipts.Count+1,cleared.Receipts.Count);
        Same(cleared,await Confirm(service,clear,token,LocalGmStatus.Replay));
        Same(cleared,await Confirm(service,edit,token,LocalGmStatus.Replay));
        await Verify(cleared);

        var stack=f.Assets.Items[0].Template;
        var add=new LocalGmItemCommand("local",cleared.CharacterId,Guid.NewGuid(),cleared.Revision,LocalGmItemAction.Manage,[])
            {Edit=new LocalGmInventoryEdit("add",cleared.AccountRevision,[stack.TemplateId],Count:4)
                {AutoBag=true,Templates=System.Collections.Immutable.ImmutableDictionary<uint,LocalItemTemplate>.Empty.Add(stack.TemplateId,stack)}};
        var four=await Confirm(service,add,token);
        var ten=await Confirm(service,add with {Revision=four.Revision,OperationId=Guid.NewGuid(),
            Edit=add.Edit! with {AccountRevision=four.AccountRevision,Count=6}},token);
        Check.True(ten.Items.Length==2&&ten.Items.All(row=>row.Count==5));
        Check.True(ten.Items.Any(row=>row.InstanceId==four.Items.Single().InstanceId));
        await Verify(ten);
        var extra=await Confirm(service,add with {Revision=ten.Revision,OperationId=Guid.NewGuid(),
            Edit=add.Edit! with {AccountRevision=ten.AccountRevision,Count=1}},token);
        var separate=await Confirm(service,add with {Revision=extra.Revision,OperationId=Guid.NewGuid(),
            Edit=add.Edit! with {AutoBag=false,AccountRevision=extra.AccountRevision,Count=2}},token);
        Check.True(separate.Items.Select(r=>r.Count).Order().SequenceEqual([1u,2u,5u,5u]));
    }

    private static async Task Offline()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        var f=await New("web-items-offline");
        using var service=new LocalGmOperatorService(Program.Work,new(["local"]),
            NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor());
        var edit=Upgrade(f.Assets);
        var blocked=await service.RunWebValueAsync(edit,token);
        Check.True(blocked.First.Result is LocalGmStatus.LeaseLost or LocalGmStatus.Rejected);
        Check.True(blocked.Read is null);
        await f.ColdUnchanged(f.Assets);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,token);
        var upgraded=await Confirm(service,edit,token);
        Check.True(LocalItemRules.FromWeapon(upgraded.Weapons.Single()).Attributes is {Reinforcement:12,Forge:8});
        var delete=new LocalGmItemCommand("local",upgraded.CharacterId,Guid.NewGuid(),upgraded.Revision,
            LocalGmItemAction.Delete,[Target(upgraded.Items[0])]);
        var deleted=await Confirm(service,delete,token);
        Check.True(LocalItemRules.Same(upgraded.Items[1],deleted.Items.Single()));
        Same(deleted,await Confirm(service,delete,token,LocalGmStatus.Replay));
        var store=new SqliteStateStore(f.Path);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),token)){login.Commit();f.Account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,token))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await store.ReadAssetsAsync(f.Account,token);
        Same(deleted,f.Assets);
        var replay=await f.Executor().ExecuteAsync(delete,f.Context,token);
        Check.True(replay.Prepared is null&&replay.Outcome is LocalGmOutcome {Result:LocalGmStatus.Replay});
        await f.ColdUnchanged(deleted);
    }

    private static async Task Storage()
    {
        var f=await New("manage-cargo");
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using var service=new LocalGmOperatorService(Program.Work,new(["local"]),
            NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor());
        var open=await service.RunWebValueAsync(new LocalGmCargoCommand("local",f.Assets.CharacterId,Guid.NewGuid(),LocalGmCargoAction.Capacity,
            f.Assets.AccountRevision,Capacity:8){Definition=new CashAccountCargoTests.Catalog().AccountCargo},default);
        Check.Equal(LocalGmStatus.Granted,open.First.Result);
        var a=open.Read!.Assets!;
        var stack=a.Items[0].Template;
        var sword=LocalItemRules.FromWeapon(a.Weapons.Single());
        LocalGmInventoryEdit Edit(string action,byte dest=0)=>new(action,a.AccountRevision,[],dest);
        LocalGmItemCommand Cmd(LocalGmInventoryEdit edit,params LocalItemAsset[] items)=>new("local",a.CharacterId,
            Guid.NewGuid(),a.Revision,LocalGmItemAction.Manage,[..items.Select(Target)]){Edit=edit};
        async Task Execute(LocalGmInventoryEdit edit,params LocalItemAsset[] items)
            =>a=await Confirm(service,Cmd(edit,items),default);
        async Task Reject(LocalGmItemCommand op)
        {
            var result=await service.RunWebValueAsync(op,default);
            Check.Equal(LocalGmStatus.Rejected,result.First.Result);
            Check.True(result.Read==null);
        }
        var input=System.Text.Json.JsonSerializer.SerializeToElement(new {requestId=Guid.NewGuid(),revision=a.Revision.ToString(),
            accountRevision=a.AccountRevision.ToString(),itemId=110,action="add",count=4,destination=2,slot=5});
        var request=GmWebService.ParseInventoryEdit("local",a.CharacterId,input);
        var add=request with {Edit=request.Edit! with {Templates=request.Edit.Templates.Add(110,stack)}};
        a=await Confirm(service,add,default);
        Check.True(a.Items.Single(x=>x.Location==2) is {Count:4,Slot:5});
        Same(a,await Confirm(service,add,default,LocalGmStatus.Replay));
        await Reject(Cmd(Edit("add",2) with {ItemIds=[110],Templates=add.Edit.Templates,Slot=5}));
        await Reject(Cmd(Edit("update") with {Count=6},a.Items[0]));
        await Reject(Cmd(Edit("delete") with {AccountRevision=a.AccountRevision-1},a.Items[0]));
        await Execute(Edit("update") with {Count=3},[..a.Items]);
        Check.True(a.Items.All(x=>x.Count==3));
        await Execute(Edit("move",2),[..a.Items.Where(x=>x.Location==0)]);
        Check.True(a.Items.All(x=>x.Location==2));
        await Execute(Edit("move",0),[..a.Items]);
        Check.True(a.Items.All(x=>x.Location==0));
        await Execute(Edit("copy",12),sword);
        LocalItemAsset Vault()=>LocalItemRules.All(a).Single(x=>x.Location==12);
        Check.True(sword.InstanceId!=Vault().InstanceId);
        await Execute(Edit("update") with {Upgrade=13,Forge=6,QualitySeed=2222,Durability=12,
            AmplificationType=1,AmplificationValue=90,Enchantment=12},Vault());
        Check.True(Vault().Attributes is {Reinforcement:13,Forge:6,QualitySeed:2222,Durability:12,AmplificationValue:90,Enchantment:12});
        await Execute(Edit("update") with {Upgrade=12,Forge=7,AmplificationType=2,AmplificationValue=80,RaiseOnly=true},Vault(),sword);
        Check.True(Vault().Attributes is {Reinforcement:13,Forge:7,AmplificationType:1,AmplificationValue:90});
        Check.True(LocalItemRules.All(a).Single(x=>x.InstanceId==sword.InstanceId).Attributes is {Reinforcement:12,Forge:7,AmplificationType:2,AmplificationValue:80});
        await Execute(Edit("replace") with {ItemIds=[110],Templates=add.Edit.Templates,Count=3},Vault());
        Check.True(Vault() is {Count:3,Slot:0,Template.TemplateId:110});
        var old=a;
        await Reject(Cmd(Edit("delete"),Vault(),a.Items[0]) with
            {SavePrevious=(_,_)=>throw new InvalidDataException("模拟恢复点写入失败")});
        int backups=0;
        var delete=Cmd(Edit("delete"),Vault(),a.Items[0]) with {SavePrevious=(_,_)=>backups++};
        a=await Confirm(service,delete,default);
        Check.Equal(old.Items.Length-2,a.Items.Length);
        Check.Equal(1,backups);
        Same(a,await Confirm(service,delete,default,LocalGmStatus.Replay));
        Check.Equal(1,backups);
    }

    private static async Task Special()
    {
        var f=await LocalGmGameTests.New("manage-special");
        LocalGmItemTarget Pick(LocalSpecialAsset s)=>new(s.Location,s.Slot,s.Template.TemplateId,s.InstanceId);
        async Task Execute(LocalGmInventoryEdit edit,params LocalSpecialAsset[] items)
        {
            var cmd=new LocalGmItemCommand("local",f.Assets.CharacterId,Guid.NewGuid(),f.Assets.Revision,LocalGmItemAction.Manage,
                [..items.Select(Pick)]){Edit=edit};
            var result=(LocalGmOutcome)f.Apply(await f.Executor().ExecuteAsync(cmd,f.Context,default)).Outcome!;
            Check.True(result.Result==LocalGmStatus.Granted,result.Reason??result.Status);
        }
        var ids=new[]{LocalGmSpecialTests.Avatar,LocalGmSpecialTests.Pet,LocalGmSpecialTests.Artifact};
        var add=new LocalGmInventoryEdit("add",f.Assets.AccountRevision,[..ids]);
        foreach(var id in ids)add=add with {Products=add.Products.Add(id,LocalGmSpecialTests.Product(id)!)};
        await Execute(add);
        LocalSpecialAsset[] Items()=>[..f.Account.Selected!.Gameplay.SpecialAssets.Items];
        Check.Equal(3,Items().Length);
        var pet=Items().Single(x=>x.Pet!=null);
        await Execute(new("update",f.Assets.AccountRevision,[],PetName:"小白",Satiety:80),pet);
        var original=Items();
        await Execute(new("copy",f.Assets.AccountRevision,[]),original);
        Check.Equal(6,Items().Select(x=>x.InstanceId).Distinct().Count());
        Check.Equal(6,Items().Select(LocalSpecialAssetsRules.DetailIdentity).Distinct().Count());
        Check.Equal(2,Items().Where(x=>x.Pet!=null).Select(x=>x.Pet!.NativeSerial).Distinct().Count());
        await Execute(new("delete",f.Assets.AccountRevision,[]),original);
        var cold=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(3,cold.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.True(cold.Selected.Gameplay.SpecialAssets.Items.Any(x=>x.Pet is {Name:"小白",Satiety:80}));
    }

    private static async Task Native(bool transfer,bool autoBag=false)
    {
        var f=await New("web-native-items");
        if(transfer)
        {
            var executor=f.Executor(specialItems:LocalGmSpecialTests.Product);
            foreach(uint id in new[]{LocalGmSpecialTests.Avatar,LocalGmSpecialTests.Pet})
            {
                var cmd=new LocalGmCommand($"//item {id}",Guid.NewGuid().ToString("N"));
                var result=(LocalGmOutcome)f.Apply(await executor.ExecuteAsync(cmd,f.Context,default)).Outcome!;
                Check.Equal(LocalGmStatus.Granted,result.Result);
            }
        }
        string root=Path.Combine(Program.Work,"web-items-http-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"GmWeb"));
        Directory.CreateDirectory(Path.Combine(root,"runtime"));
        string path=Path.Combine(root,"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,root);
        await store.InitializeLocalEntryAsync(default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
        {
            login.Commit();
            await store.ReleaseOwnerAsync(login.Proposed.OwnerGuid,default);
        }
        var quests=new LocalGameplayRulesTests.QuestCatalog(LocalQuestCatalog.Parse(62,LocalGameplayRulesTests.MeetNpc) with {Name="亡者峡谷"});
        using var effective=autoBag?EffectiveConfiguration.Load(Program.Root):null;
        string pvf=effective?.PvfPath??ResourceCacheTests.Write("web-native-inventory",
            ("list/equipment.lst","120 `equipment/sword.equ`\n400990526 `equipment/creature/seria.equ`\n63501 `equipment/creature/artifact_red/tooth.equ`\n39000 `equipment/character/swordman/avatar/cap/hat.equ`"u8.ToArray(),0),
            ("equipment/creature/seria.equ","[name]\n`Seria`\n[equipment type]\n`[creature]` 0\n[usable job]\n`[all]`\n[/usable job]\n[usable period]\n30\n"u8.ToArray(),0),
            ("equipment/creature/artifact_red/tooth.equ","[name]\n`Tooth`\n[equipment type]\n`[artifact red]` 0\n"u8.ToArray(),0),
            ("equipment/character/swordman/avatar/cap/hat.equ","[name]\n`Hat`\n[equipment type]\n`[hat avatar]` 0\n[avatar select ability]\n2 `[INT]` `+` 20 7 `[HP]` `+` 50\n[/avatar select ability]\n"u8.ToArray(),0),
            ("list/stackable.lst","110 `stackable/material.stk`\n3037 `stackable/cube.stk`\n490704427 `stackable/mould.stk`\n490012391 `stackable/skin.stk`"u8.ToArray(),0),
            ("stackable/cube.stk","[stackable type]\n`[material]` 0\n[stack limit]\n2000\n[weight]\n0\n"u8.ToArray(),0),
            ("etc/weaponskiniteminfo.dat","120 1 `Sword` 0 0"u8.ToArray(),0),
            ("etc/goldlimitbylevel.etc",System.Text.Encoding.UTF8.GetBytes("[gold limit from level] "+
                string.Join(" ",Enumerable.Range(0,101).Select(x=>$"{x} 1000000"))+" [/gold limit from level]"),0),
            ("skin/weaponskincontainer.etc",System.Text.Encoding.UTF8.GetBytes("[make enchanted skin] [recipe] 1 [enchanted result] 490012391 [material] 490704427 `fixed` 1 [/material] [/recipe] "+
                "[recipe] 2 [enchanted result] 10308800 [material] 490704411 `fixed` 1 [/material] [/recipe] [/make enchanted skin]"),0),
            ("stackable/mould.stk","[stackable type]\n`[material]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[stack limit]\n20\n[weight]\n0\n"u8.ToArray(),0),
            ("stackable/skin.stk","[stackable type]\n`[waste]` 0\n[attach type]\n`[account]`\n[action type]\n`[add skin storage]` 40000\n[action target]\n`[character]`\n[action expiration info]\n`[unlimit]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[weight]\n0\n"u8.ToArray(),0),
            ("equipment/sword.equ","[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[durability]\n45\n[weight]\n0\n"u8.ToArray(),0),
            ("stackable/material.stk","[stackable type]\n`[material]` 0\n[stack limit]\n20\n[weight]\n0\n"u8.ToArray(),0));
        using var resources=new PvfResourceProvider(pvf,effective?.ClientProfilePath);
        using var operators=new LocalGmOperatorService(root,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
            craft:autoBag?new LocalEquipmentCraftCatalog(resources):null,webExecutor:()=>f.Executor(quests,store:store));
        var guilds=new LocalGuildFileStore(root);var guildState=new LocalGuildState();
        new LocalGuildRegistry(guildState).Create(new(1,"Tom","local",0,0,100),"First","",null,1);
        guilds.Save(guildState);
        var loginAccounts=new RemoteAccounts(Path.Combine(root,"accounts.db"),TimeSpan.FromHours(1));
        var web=new GmWebService(root,pvf,null,path,operators,new LocalPvfItemTemplates(resources),
            quests,new LocalCommerceCatalog(resources),NullLogger<GmWebService>.Instance,store)
            {WeaponSkinCatalog=new(resources,new LocalPlayerMailPolicy(resources,new LocalPvfItemTemplates(resources))),
                LoginAccounts=loginAccounts,Guilds=new LocalGuildService(guilds,null,NullLogger.Instance)};
        string? url=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL","http://127.0.0.1:0");
            await web.StartAsync(timeout.Token);
            var ready=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root,"runtime","gm-web.json")));
            var uri=new Uri(ready.GetProperty("url").GetString()!);
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=uri};
            http.DefaultRequestHeaders.Add("Origin",uri.GetLeftPart(UriPartial.Authority));
            http.DefaultRequestHeaders.Add("X-GM-Request","1");
            if(transfer){await TransferHttp(http,root,path,loginAccounts,timeout.Token);return;}
            Task<JsonElement> Read()=>http.GetFromJsonAsync<JsonElement>("api/characters/1/inventory",timeout.Token);
            async Task<JsonElement> Post(object body)
            {
                using var response=await http.PostAsJsonAsync("api/characters/1/manage-items",body,timeout.Token);
                string text=await response.Content.ReadAsStringAsync(timeout.Token);
                Check.True(response.IsSuccessStatusCode,$"{response.StatusCode} {text}");
                return JsonSerializer.Deserialize<JsonElement>(text);
            }
            var before=await Read();
            if(autoBag)
            {
                foreach(var count in new[]{300,1500})
                {
                    var wallet=(await Read())[0];
                    await Post(new {action="add",autoBag=true,requestId=Guid.NewGuid(),itemId=3037,count,
                        revision=wallet.GetProperty("revision"),accountRevision=wallet.GetProperty("accountRevision")});
                }
                var material=(await Read()).EnumerateArray().Single(x=>x.GetProperty("itemId").GetInt32()==3037);
                Check.Equal(1800,material.GetProperty("count").GetInt32());
                Check.Equal(367,material.GetProperty("slot").GetInt32());
                await Post(new {action="add",requestId=Guid.NewGuid(),itemId=101000720,count=1,
                    revision=material.GetProperty("revision"),accountRevision=material.GetProperty("accountRevision"),
                    equipment=new {upgradeLevel=12,amplifyType=1,forgingLevel=8}});
                var weapon=(await Read()).EnumerateArray().Single(x=>x.GetProperty("itemId").GetInt32()==101000720);
                Check.Equal(12,weapon.GetProperty("upgradeLevel").GetInt32());
                Check.Equal(8,weapon.GetProperty("forgingLevel").GetInt32());
                Check.Equal(1,weapon.GetProperty("amplificationType").GetInt32());
                Check.Equal(7,weapon.GetProperty("amplificationValue").GetInt32());
                return;
            }
            await GuildRankingHttp(http,guilds,timeout.Token);
            Check.Equal(4,before.GetArrayLength());
            Check.True(before.EnumerateArray().Skip(1).All(x=>x.GetProperty("manageable").GetBoolean()));
            await Post(new {requestId=Guid.NewGuid(),revision=before[0].GetProperty("revision"),
                accountRevision=before[0].GetProperty("accountRevision"),action="add",destination=2,slot=3,itemId=110,count=3});
            var item=(await Read()).EnumerateArray().Single(x=>x.GetProperty("listType").GetInt32()==2);
            Check.Equal(3,item.GetProperty("count").GetInt32());
            var target=new {listType=2,slot=3,instanceId=item.GetProperty("instanceId"),expectedItemId=110};
            var edit=await Post(new {requestId=Guid.NewGuid(),revision=item.GetProperty("revision"),
                accountRevision=item.GetProperty("accountRevision"),action="update",items=new[]{target},count=2});
            Check.True(File.Exists(Path.Combine(root,"runtime","gm-restore",edit.GetProperty("backup").GetString()!)));
            var changed=(await Read()).EnumerateArray().Single(x=>x.GetProperty("listType").GetInt32()==2);
            Check.Equal(2,changed.GetProperty("count").GetInt32());
            await Post(new {requestId=Guid.NewGuid(),revision=changed.GetProperty("revision"),
                accountRevision=changed.GetProperty("accountRevision"),action="delete",items=new[]{target}});
            var after=await Read();
            Check.Equal(before.GetArrayLength(),after.GetArrayLength());
            var sword=after.EnumerateArray().Skip(1).Single(x=>x.GetProperty("kind").GetString()=="Weapon");
            var source=new LocalGmItemTarget(0,sword.GetProperty("slot").GetUInt16(),120,
                Guid.Parse(sword.GetProperty("instanceId").GetString()!));
            var options=await operators.RunWebValueAsync(new LocalGmItemCommand("local",1,Guid.NewGuid(),long.Parse(sword.GetProperty("revision").GetString()!),
                LocalGmItemAction.Options,[source],Options:new(7,0,0,[])),timeout.Token);
            Check.True(options.First.Result==LocalGmStatus.Granted,$"GM options {options.First.Status}: {options.First.Reason}");
            Check.Equal(7u,LocalItemRules.FromWeapon(options.Read!.Assets!.Weapons.Single()).Attributes.ChangeAbility);
            Check.Equal(7u,LocalAssetsModule.ItemView(LocalItemRules.FromWeapon(options.First.Assets!.Weapons.Single())).ChangeAbility);
            var view=await http.GetFromJsonAsync<JsonElement>("api/characters/1/equipment-options",timeout.Token);
            Check.True(view.GetProperty("catalogMissing").GetBoolean()&&!view.GetProperty("editable").GetBoolean());
            Check.True(view.GetProperty("refusal").GetString()!.Contains("没有符合本版词条表的装备",StringComparison.Ordinal));
            var gear=view.GetProperty("items").EnumerateArray().Single();
            Check.Equal(120,gear.GetProperty("itemId").GetInt32());
            Check.Equal(7,gear.GetProperty("savedOptions").GetProperty("option").GetInt32());
            await Post(new {requestId=Guid.NewGuid(),revision=options.First.Assets!.Revision,
                accountRevision=options.First.Assets.AccountRevision,action="copy",destination=2,slot=7,
                items=new[]{new {listType=0,slot=source.Slot,instanceId=source.InstanceId,expectedItemId=120}}});
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly}.ToString());
            db.Open();
            using var command=db.CreateCommand();
            command.CommandText="SELECT change_ability FROM native_item_growth WHERE list=2 AND slot=7";
            Check.Equal(7L,(long)command.ExecuteScalar()!);
            await SpecialHttp(http,Read,Post,timeout.Token);
            Check.Equal(LocalWeaponSkinRules.AccountSkin,web.WeaponSkinCatalog!.Prepare(120,1).Recipe!.Product.TemplateId);
            var cards=await http.GetFromJsonAsync<JsonElement>("api/skin-cards",timeout.Token);
            Check.Equal(2,cards.GetArrayLength());
            var current=(await Read())[0];
            var skin=new {action="add",revision=current.GetProperty("revision"),accountRevision=current.GetProperty("accountRevision"),
                requestId=Guid.NewGuid(),itemId=cards[0].GetProperty("itemId").GetUInt32(),count=1,destination=0,skinWeapon=120};
            using(var invalid=await http.PostAsJsonAsync("api/characters/1/manage-items",skin with {skinWeapon=110},timeout.Token))
                Check.True(!invalid.IsSuccessStatusCode);
            await Post(skin);
            Check.True((await Post(skin)).GetProperty("replay").GetBoolean());
            var stored=await Confirm(operators,GmWebService.ParseInventoryEdit("local",1,JsonSerializer.SerializeToElement(skin)),
                timeout.Token,LocalGmStatus.Replay);
            Check.Equal(120u,LocalWeaponSkinRules.Appearance(stored.Items.Single(i=>i.Template.TemplateId==LocalWeaponSkinRules.AccountSkin)));
            var direct=new {action="add",autoBag=true,revision=stored.Revision,accountRevision=stored.AccountRevision,
                requestId=Guid.NewGuid(),itemId=3037,count=300,destination=0};
            await Post(direct);
            var cube=(await Read()).EnumerateArray().Single(x=>x.GetProperty("itemId").GetInt32()==3037);
            Check.Equal(367,cube.GetProperty("slot").GetInt32());
            var topup=direct with {count=1500,requestId=Guid.NewGuid(),
                revision=long.Parse(cube.GetProperty("revision").GetString()!),
                accountRevision=long.Parse(cube.GetProperty("accountRevision").GetString()!)};
            await Post(topup);
            Check.True((await Post(topup)).GetProperty("replay").GetBoolean());
            var filled=(await Read()).EnumerateArray().Single(x=>x.GetProperty("itemId").GetInt32()==3037);
            Check.Equal(1800,filled.GetProperty("count").GetInt32());
            Check.Equal(cube.GetProperty("instanceId").GetString()!,filled.GetProperty("instanceId").GetString()!);
            var overflow=topup with {count=201,requestId=Guid.NewGuid(),
                revision=long.Parse(filled.GetProperty("revision").GetString()!),
                accountRevision=long.Parse(filled.GetProperty("accountRevision").GetString()!)};
            using(var rejected=await http.PostAsJsonAsync("api/characters/1/manage-items",overflow,timeout.Token))
            {
                Check.Equal(HttpStatusCode.Conflict,rejected.StatusCode);
                var issue=await rejected.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
                Check.Equal("cargo_full",issue.GetProperty("reason").GetString()!);
            }
            var intact=(await Read()).EnumerateArray().Single(x=>x.GetProperty("itemId").GetInt32()==3037);
            Check.Equal(1800,intact.GetProperty("count").GetInt32());
            await Post(new {action="add",itemId=120,count=1,requestId=Guid.NewGuid(),overflow.revision,overflow.accountRevision,
                equipment=new {upgradeLevel=12,forgingLevel=8,amplifyType=0}});
            Check.True((await Read()).EnumerateArray().Any(x=>x.GetProperty("itemId").GetInt32()==120
                &&x.GetProperty("upgradeLevel").GetInt32()==12&&x.GetProperty("forgingLevel").GetInt32()==8));
            const string pathQuests="api/characters/1/quests";
            foreach(string action in new[]{"accept","ready","complete","uncomplete"})
            {
                var state=await http.GetFromJsonAsync<JsonElement>(pathQuests,timeout.Token);
                Check.True(state.GetProperty("canEdit").GetBoolean());
                using var reply=await http.PostAsJsonAsync(pathQuests,new {action,questIds=new[]{62},requestId=Guid.NewGuid(),
                    revision=state.GetProperty("revision")},timeout.Token);
                Check.True(reply.IsSuccessStatusCode,await reply.Content.ReadAsStringAsync(timeout.Token));
                var saved=await http.GetFromJsonAsync<JsonElement>(pathQuests,timeout.Token);
                Check.True(saved.GetProperty("quests").EnumerateArray().Any(x=>x.GetProperty("questId").GetInt32()==62),"Missing quest after "+action);
                var entry=saved.GetProperty("quests").EnumerateArray().Single(x=>x.GetProperty("questId").GetInt32()==62);
                Check.Equal(action switch {"accept"=>"active","ready"=>"ready","complete"=>"completed",_=>"available"},
                    entry.GetProperty("status").GetString()!);
                if(action=="ready")Check.True(entry.GetProperty("gmReady").GetBoolean()&&entry.GetProperty("trigger").GetInt32()==0);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);
            await web.StopAsync(default);
        }
    }

    private static async Task SpecialHttp(HttpClient http,Func<Task<JsonElement>> read,Func<object,Task<JsonElement>> post,CancellationToken token)
    {
        var caps=(await http.GetFromJsonAsync<JsonElement>("api/capabilities",token)).GetProperty("items");
        foreach(string key in new[]{"give.avatar","give.creature"})
            Check.True(caps.EnumerateArray().Single(x=>x.GetProperty("key").GetString()==key).GetProperty("implemented").GetBoolean());
        foreach(var (id,kind,grant,amount) in new[]{(400990526,"creature","creature",2),(63501,"artifact red","creature",1),(39000,"hat avatar","avatar",1)})
        {
            var detail=await http.GetFromJsonAsync<JsonElement>("api/items/"+id,token);
            Check.True(detail.GetProperty("grantable").GetBoolean(),detail.ToString());
            Check.Equal(kind,detail.GetProperty("type").GetString()!);
            Check.Equal(grant,detail.GetProperty("grant").GetString()!);
            var wallet=(await read())[0];
            var op=new Dictionary<string,object>{["action"]="add",["requestId"]=Guid.NewGuid(),["itemId"]=id,["count"]=amount,
                ["revision"]=wallet.GetProperty("revision"),["accountRevision"]=wallet.GetProperty("accountRevision"),["destination"]=0};
            if(grant=="avatar")
            {
                Check.True(detail.GetProperty("abilities").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual([2,7]));
                op["avatarAbility"]=7;
            }
            long start=DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
            await post(op);
            Check.True((await post(op)).GetProperty("replay").GetBoolean());
            var granted=(await read()).EnumerateArray().Where(x=>x.GetProperty("itemId").GetInt32()==id).ToArray();
            Check.Equal(amount,granted.Length);
            Check.True(granted.All(x=>x.GetProperty("listType").GetInt32()==(grant=="avatar"?1:7)));
            if(id==400990526)
            {
                Check.Equal(2592000,detail.GetProperty("lifetimeSeconds").GetInt32());
                Check.True(granted.All(x=>x.GetProperty("petName").GetString()=="Seria"&&x.GetProperty("expiresAt").GetInt64()>=start
                    &&x.GetProperty("expiresAt").GetInt64()<=DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds()));
            }
            if(id==63501)Check.Equal(160,granted.Single().GetProperty("slot").GetInt32());
            if(id==39000)Check.Equal(7,granted.Single().GetProperty("durability").GetInt32());
        }
    }

    // 公会排名点数：留空按实际数据，超过客户端标尺上限或页面数据已过期时拒绝，保存后写进公会存档。
    private static async Task GuildRankingHttp(HttpClient http,LocalGuildFileStore guilds,CancellationToken token)
    {
        async Task<JsonElement> Ranking()=>(await http.GetFromJsonAsync<JsonElement>("api/guild-hall?guildId=1",token)).GetProperty("selected").GetProperty("ranking");
        async Task<HttpStatusCode> Post(int contribution,int lastDuel,JsonElement expected)
        {
            using var response=await http.PostAsJsonAsync("api/guild-hall/ranking",new Dictionary<string,object?>
            {
                ["expected"]=expected,
                ["guildId"]=1,["previousRank"]=3,["current0"]=null,["current1"]=null,["current2"]=contribution,["current3"]=0,["current4"]=null,["current5"]=null,
                ["last0"]=10,["last1"]=0,["last2"]=0,["last3"]=0,["last4"]=0,["last5"]=lastDuel
            },token);
            return response.StatusCode;
        }
        var opened=await Ranking();
        Check.Equal(HttpStatusCode.OK,await Post(500,7000,opened));
        Check.Equal(HttpStatusCode.Conflict,await Post(400,1,opened));
        var ranking=await Ranking();
        Check.Equal(HttpStatusCode.BadRequest,await Post(1001,1,ranking));
        Check.Equal(501L,ranking.GetProperty("currentTotal").GetInt64());Check.Equal(7010L,ranking.GetProperty("lastTotal").GetInt64());
        Check.Equal(1u,ranking.GetProperty("lastRank").GetUInt32());Check.Equal(3u,ranking.GetProperty("previousRank").GetUInt32());
        var items=ranking.GetProperty("items");
        Check.Equal(6,items.GetArrayLength());Check.Equal(JsonValueKind.Null,items[0].GetProperty("current").ValueKind);
        Check.Equal(500,items[2].GetProperty("current").GetInt32());
        Check.Equal(7000u,guilds.Load().Guilds.Single().Ranking.Last[5]);
    }

    private static async Task TransferHttp(HttpClient http,string root,string path,RemoteAccounts login,CancellationToken token)
    {
        async Task<JsonElement> Post(string action,object body,bool fails=false)
        {
            using var response=await http.PostAsJsonAsync("api/transfer/"+action,body,token);
            string text=await response.Content.ReadAsStringAsync(token);
            Check.True(fails?response.StatusCode==System.Net.HttpStatusCode.Conflict:response.IsSuccessStatusCode,
                $"{action}: {response.StatusCode} {(response.IsSuccessStatusCode?"unexpected success":text)}");
            return JsonSerializer.Deserialize<JsonElement>(text);
        }
        object? Sql(string query)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite,
                Pooling=false,ForeignKeys=true}.ToString());
            db.Open();
            using var c=db.CreateCommand();
            c.CommandText=query;
            return c.ExecuteScalar();
        }
        var groups=GmRoleArchive.Personal;
        const string account="local";
        var original=Sql("SELECT name FROM s9a1_local_entry_characters WHERE id=1");
        var data=(await Post("export",new {account,local=1,groups})).GetProperty("data").GetString()!;
        var preview=await Post("preview",new {data});
        Check.Equal(1,preview.GetProperty("roles").GetArrayLength());
        Check.Equal(2,preview.GetProperty("roles")[0].GetProperty("special").GetInt32());
        Check.Equal((string)original!,preview.GetProperty("roles")[0].GetProperty("name").GetString());
        var created=await Post("import",new {account,mode="new",groups,data,index=0});
        long local=created.GetProperty("characterId").GetInt64();
        Check.True(local>1);
        string NewName()=>(string)Sql($"SELECT name FROM s9a1_local_entry_characters WHERE id={local}")!;
        string Rev()=>Sql($"SELECT revision FROM s9a1_local_entry_characters WHERE id={local}")!.ToString()!;
        string Inventory()=>(string)Sql($"SELECT group_concat(instance_id) FROM s9a1_local_item_assets WHERE character_id={local}")!;
        string targetName=NewName();
        Check.Equal("1_"+original,targetName);
        var backups=new HashSet<string>();
        for(int n=0;n<2;n++)
        {
            var revision=Rev();
            var old=Inventory();
            var result=await Post("import",new {account,local,mode="overwrite",groups,data,index=0,revision});
            Check.Equal(local,result.GetProperty("characterId").GetInt64());
            var backup=result.GetProperty("backup").GetString()!;
            Check.True(backup.StartsWith($"role-{local}-",StringComparison.Ordinal)&&backup.EndsWith(".gm100",StringComparison.Ordinal));
            Check.True(backups.Add(backup)&&File.Exists(Path.Combine(root,"runtime","gm-restore",backup)));
            Check.Equal(targetName,NewName());
            Check.True(Rev()!=revision&&Inventory()!=old);
            Check.Equal(4L,(long)Sql("SELECT count(DISTINCT instance_id) FROM s9a1_local_item_assets")!);
            Check.Equal((string)original!,(string)Sql("SELECT name FROM s9a1_local_entry_characters WHERE id=1")!);
            await Post("import",new {account,local,mode="overwrite",groups,data,index=0,revision},true);
        }
        string last=Rev(),saved=Inventory();
        Sql($"CREATE TRIGGER fail_gm_import BEFORE INSERT ON s9a1_local_item_assets WHEN NEW.character_id={local} BEGIN SELECT RAISE(ABORT,'fail_gm_import'); END;");
        await Post("import",new {account,local,mode="overwrite",groups,data,index=0,revision=last},true);
        Sql("DROP TRIGGER fail_gm_import");
        Check.Equal(last,Rev());
        Check.Equal(saved,Inventory());
        // Simulate a different base job in the synthetic archive; exercise the full
        // cross-job replacement path, not PVF skills or a live client.
        var pack=GmRoleArchive.Decode(Convert.FromBase64String(data));
        pack.Roles[0]=pack.Roles[0] with {Job=4};
        pack.Roles[0].Data.Fields["job"]=4L;
        var priest=Convert.ToBase64String(GmRoleArchive.Encode(pack));
        await Post("import",new {account,local,mode="overwrite",groups,data=priest,index=0,revision=Rev()});
        Check.Equal(4L,(long)Sql($"SELECT job FROM s9a1_local_entry_characters WHERE id={local}")!);
        Check.Equal(4L,(long)Sql($"SELECT job FROM character WHERE id=(SELECT native_id FROM s9a1_roster WHERE local_id={local})")!);
        Check.Equal(0L,(long)Sql("SELECT job FROM s9a1_local_entry_characters WHERE id=1")!);
        const string target="gmmirror";
        string password=Guid.NewGuid().ToString("N");
        Sql("""
            INSERT INTO native_adventure_account(account_id,name,experience)
            VALUES((SELECT native_id FROM s9a1_accounts WHERE local_key='local'),'一二三四五六七八',12345)
            ON CONFLICT(account_id) DO UPDATE SET name=excluded.name,experience=excluded.experience;
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES((SELECT native_id FROM s9a1_accounts WHERE local_key='local'),'s9a1_account_friends','{"LastActor":1}',datetime('now'));
            """);
        var clone=await Post("clone",new {account,target,password});
        Check.Equal(2,clone.GetProperty("count").GetInt32());
        Check.Equal("一二三四五六七八",(string)Sql("SELECT name FROM native_adventure_account WHERE account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='local')")!);
        Check.Equal("1_一二三四五六七",(string)Sql("SELECT name FROM native_adventure_account WHERE account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='gmmirror')")!);
        Check.Equal(12345L,(long)Sql("SELECT experience FROM native_adventure_account WHERE account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='gmmirror')")!);
        Check.Equal(0L,(long)Sql("SELECT count(*) FROM native_account_doc WHERE domain='s9a1_account_friends' AND account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='gmmirror')")!);
        var shared=new[]{"common","adventure"};
        string sharedData=(await Post("export",new {account,groups=shared})).GetProperty("data").GetString()!;
        Sql("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES((SELECT native_id FROM s9a1_accounts WHERE local_key='gmmirror'),'s9a1_account_friends','{"LastActor":3}',datetime('now'));
            UPDATE native_account_doc SET payload='{}' WHERE domain='s9a1_account_friends' AND account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='local');
            """);
        await Post("import",new {account=target,mode="new",groups=shared,data=sharedData});
        Check.Equal(3L,(long)Sql("SELECT json_extract(payload,'$.LastActor') FROM native_account_doc WHERE domain='s9a1_account_friends' AND account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='gmmirror')")!);
        await Post("import",new {account,mode="new",groups=shared,data=sharedData});
        Check.Equal(1L,(long)Sql("SELECT json_extract(payload,'$.LastActor') FROM native_account_doc WHERE domain='s9a1_account_friends' AND account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='local')")!);
        Check.Equal(2L,(long)Sql("SELECT count(*) FROM s9a1_local_entry_characters WHERE account='gmmirror'")!);
        Check.Equal(8L,(long)Sql("SELECT count(DISTINCT instance_id) FROM s9a1_local_item_assets")!);
        Check.Equal(8L,(long)Sql("""
            SELECT count(DISTINCT json_extract(v.value,'$.InstanceId')) FROM s9a1_local_entry_characters c,
            json_each(c.gameplay_json,'$.SpecialAssets.Items') v
            """)!);
        Check.Equal(4L,(long)Sql("""
            SELECT count(DISTINCT json_extract(v.value,'$.Pet.NativeSerial')) FROM s9a1_local_entry_characters c,
            json_each(c.gameplay_json,'$.SpecialAssets.Items') v
            """)!);
        await Post("clone",new {account,target,password},true);
        var started=login.Login(target,password,null,false);
        Check.Equal(RemoteAccounts.Result.Ok,started.Result);
        string changed=Guid.NewGuid().ToString("N");
        await Post("password",new {account=target,password=changed});
        Check.True(login.Resolve(started.Ticket)==null);
        Check.Equal(RemoteAccounts.Result.WrongPassword,login.Login(target,password,null,false).Result);
        Check.Equal(RemoteAccounts.Result.Ok,login.Login(target,changed,null,false).Result);

        // 旧单机号只允许绑定到从未入档的新注册号，绑定必须保留 UID、全部角色 ID 和物品实例。
        const string fresh="legacyowner";
        Check.Equal(RemoteAccounts.Result.Ok,login.Register(fresh,password));
        var beforePassword=login.Login(fresh,password,null,false);
        Check.Equal(RemoteAccounts.Result.Ok,beforePassword.Result);
        await Post("password",new {account=fresh,password=changed});
        Check.True(login.Resolve(beforePassword.Ticket)==null);
        var beforeBind=login.Login(fresh,changed,null,false);
        Check.Equal(RemoteAccounts.Result.Ok,beforeBind.Result);
        long legacyUid=(long)Sql("SELECT native_id FROM s9a1_accounts WHERE local_key='local'")!;
        string Ids()=>(string)Sql($"""
            SELECT group_concat(pair) FROM (
                SELECT r.local_id||':'||r.native_id AS pair FROM s9a1_roster r JOIN character c ON c.id=r.native_id
                WHERE c.account_id={legacyUid} ORDER BY r.local_id)
            """)!;
        string ids=Ids(),items=Inventory();
        await Post("rename",new {account,target=fresh},true);
        await Post("bind-legacy",new {account=target,target=fresh,legacyUid},true);
        await Post("bind-legacy",new {account,target,legacyUid},true);
        await Post("bind-legacy",new {account,target="unregistered",legacyUid},true);
        await Post("bind-legacy",new {account,target=fresh,legacyUid=legacyUid+1},true);
        Check.Equal(fresh,login.Resolve(beforeBind.Ticket)!);
        await Post("bind-legacy",new {account,target=fresh,legacyUid});
        Check.True(login.Resolve(beforeBind.Ticket)==null);
        Check.Equal(RemoteAccounts.Result.Ok,login.Login(fresh,changed,null,false).Result);
        await SqliteStateStore.OpenPlayers(path,root).InitializeLocalEntryAsync(token);
        Check.True(Sql("SELECT 1 FROM s9a1_accounts WHERE local_key='local'")==null);
        Check.Equal(legacyUid,(long)Sql("SELECT native_id FROM s9a1_accounts WHERE local_key='legacyowner'")!);
        Check.Equal(2L,(long)Sql("SELECT count(*) FROM s9a1_local_entry_characters WHERE account='legacyowner'")!);
        Check.Equal(ids,Ids());
        Check.Equal(items,Inventory());
        Check.Equal(RemoteAccounts.Result.Ok,login.Register("nextowner",password));
        await Post("bind-legacy",new {account,target="nextowner",legacyUid},true);
        await Post("provision-accounts",new {});
        Check.True(Sql("SELECT 1 FROM s9a1_accounts WHERE local_key='nextowner'")!=null);
    }
}
