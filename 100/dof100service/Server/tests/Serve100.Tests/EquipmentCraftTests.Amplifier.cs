using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    internal static async Task Amplifier()
    {
        const uint coat=100090536,device=490708084;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);
        var mythology=new LocalOculusBossEquipmentCatalog(provider,templates);mythology.Prepare();
        templates.Prepare([coat]);templates.PrepareGm(device);
        var catalog=new LocalEquipmentCraftCatalog(provider,items:templates,mythology:mythology);
        catalog.Prepare([coat,device]);templates.Prepare(catalog.TemplateIds);

        var myth=mythology.WithMythology(templates.Get(coat)!);
        var options=new LocalMythologyState(myth.MythologyHash!,3,2,1,5);
        var raw=LocalMythologyRules.Raw(options).ToArray();raw[60]=2;raw.AsSpan(61,8).Fill(255);
        var source=new LocalItemAsset(Guid.NewGuid(),myth,1,0,24,new(393463027,60){Mythology=options},[..raw],[]);
        source=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {Reinforcement=10,AmplificationType=3});
        var stack=LocalGiftBoxRules.Grant(templates.GetGm(device)!,2,DateTimeOffset.UtcNow);
        var f=await QuestCinematicTests.Fixture.Create("portable-amplifier");
        await f.Save(f.Account.Selected! with {Level=100});
        InsertCraftRows(f,source,new(Guid.NewGuid(),stack.Template,2,0,8,stack.Attributes,stack.Raw119,[]));
        var before=f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Amplify,0,24,coat,8){RawMethod=1};
        LocalEquipmentCraftPlan Attempt(int draw)=>LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,draw,rewardSeed:0);
        var win=Attempt(60000);var loss=Attempt(59999);
        foreach(var plan in new[]{win,loss})
        {
            Check.Equal(before.Gold,plan.Assets.Gold);
            Check.True(LocalItemRules.Same(Item(before,device) with {Count=1},Item(plan.Assets,device)));
        }
        Check.True(win.Result is {Succeeded:true,NewLevel:11});
        Check.True(LocalItemRules.Same(LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {Reinforcement=11}),Item(win.Assets,coat)));
        Check.True(loss.Result is {Succeeded:false,ResultCode:3});
        using(var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,before,loss.Assets,catalog,templates,default))
        {write.Commit();f.Account=write.ProposedAccount;}
        await f.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.InstanceId!=source.InstanceId));
        Check.Equal(1u,Item(f.Assets,3243).Count);Check.Equal(1u,Item(f.Assets,3244).Count);
        Check.Equal(410u,Item(f.Assets,3037).Count);Check.Equal(1u,Item(f.Assets,490023249).Count);
    }
    internal static async Task DestroyedEpic()
    {
        const uint earring=100390328,device=490708084;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([earring]);templates.PrepareGm(device);
        var catalog=new LocalEquipmentCraftCatalog(provider,new LocalCommerceCatalog(provider),templates);
        catalog.Prepare([earring,device]);templates.Prepare(catalog.TemplateIds);
        var recipe=new LocalEpicPieceCatalog(provider).Recipe(earring)!;
        var gear=LocalGiftBoxRules.Grant(templates.Get(earring)!,1,DateTimeOffset.UtcNow);
        var stack=LocalGiftBoxRules.Grant(templates.GetGm(device)!,1,DateTimeOffset.UtcNow);
        var source=new LocalItemAsset(Guid.NewGuid(),gear.Template,1,0,24,gear.Attributes,gear.Raw119,[]);
        source=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {Reinforcement=10,AmplificationType=3});
        var f=await QuestCinematicTests.Fixture.Create("destroyed-epic");
        await f.Save(f.Account.Selected! with {Level=100});
        InsertCraftRows(f,source,new(Guid.NewGuid(),stack.Template,1,0,8,stack.Attributes,stack.Raw119,[]));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        string path=Path.Combine(Program.Work,"destroyed-epic-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.File,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var plan=LocalEquipmentCraftRules.Plan(account,before,new(1,LocalEquipmentCraftMethod.Amplify,0,24,earring,8){RawMethod=1},
            catalog,templates,0,rewardSeed:77);
        Check.True(plan.Result is {Succeeded:false,ResultCode:3});
        using(await store.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,templates,default)){}
        Check.Equal(0,(await store.ReadEpicPiecesAsync(account,default))!.Count);
        using(var write=await store.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,templates,default))
        {write.Commit();account=write.ProposedAccount;}
        var wallet=(await store.ReadEpicPiecesAsync(account,default))!;
        Check.Equal(1,wallet.Count);Check.True(wallet[recipe.Piece] is >=90 and <=110);
        var after=await store.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.All(after).All(row=>row.Template.TemplateId is not (earring or device)));
        Check.True(Item(after,3037).Count>0);
    }
}
