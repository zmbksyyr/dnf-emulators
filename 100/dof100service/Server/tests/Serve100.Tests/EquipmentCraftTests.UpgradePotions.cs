using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    internal static async Task UpgradePotions()
    {
        const uint secret=490705647,other=490709401,shortUsual=10004744,guild=490001533;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        uint[] ids=[10004744,10004745,490705644,490705647,490706846,490707350,490709400,490709401,
            490001533,490001534,490005584,490018943];
        items.Prepare(ids);
        foreach(uint id in ids)
        {
            var effect=items.GetPotion(id)?.Upgrade??throw new Exception($"No upgrade potion effect for {id}");
            items.PrepareGm(id);
            Check.Equal(items.Get(id)!,items.GetGm(id)!);
            bool usual=id is 10004744 or 490705644 or 490709400 or 490001533 or 490005584 or 490018943;
            Check.Equal(usual?LocalEquipmentCraftMethod.Reinforce:LocalEquipmentCraftMethod.Amplify,effect.Method);
            Check.Equal(id is 10004744 or 10004745?3000:1000,effect.BonusWeight);
            Check.Equal(id is 490001533 or 490001534,effect.RequiresGuild);
        }
        var f=await Seed("c44-upgrade-potions");
        f.Sql("UPDATE local_entry_characters SET bag_expansion=24");
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        LocalItemAsset Row(uint id,ushort slot)
        {
            var grant=LocalGiftBoxRules.Grant(items.GetGm(id)!,1,DateTimeOffset.FromUnixTimeMilliseconds(now));
            return new(Guid.NewGuid(),grant.Template,1,0,slot,grant.Attributes,grant.Raw119,[]);
        }
        InsertCraftRows(f,Row(secret,97),Row(other,98),Row(shortUsual,99),Row(guild,100));
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var packet=LocalPotionPackets.Read(Convert.FromHexString("610000E3470000EF923F1D00000000"));
        var use=new LocalPotionUseCommand(1,packet.Slot,packet.List,packet.NativeReference,packet.TemplateId,packet.Reserved);
        var executor=new LocalPotionExecutor(f.Store,items,new FoundationExecutor(),()=>now);
        async Task Use(LocalPotionUseCommand command)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);
            using var prepared=effect.Prepared;
            Check.True(prepared is not null,(effect.Outcome as LocalPotionOutcome)?.Reason??"Potion did not prepare");
            var outcome=(LocalPotionOutcome)prepared!.Success.Outcome!;
            Check.True(prepared.Commit() is null);f.Account=outcome.Account;
            await f.Reconnect(Guid.NewGuid());
        }
        var dungeon=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[]);
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,use,items.GetPotion(secret)!,now,dungeon));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,use with {Slot=98},items.GetPotion(secret)!,now));
        var memberUse=use with {Slot=100,TemplateId=guild};
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,memberUse,items.GetPotion(guild)!,now));
        Check.True(LocalPotionRules.Plan(f.Account,f.Assets,memberUse,items.GetPotion(guild)!,now,guildMember:true)
            .Character.Gameplay.ReinforcementPotion is {BonusWeight:1000});
        await Use(use);
        var profile=f.Account.Selected!.Gameplay;
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Template.TemplateId!=secret));
        Check.Equal(now+1800000,profile.PotionCooldowns["group:352"]);
        Check.Equal(new LocalActiveUpgradePotion(1000,now+1800000),profile.AmplificationPotion!);
        var sameGroup=use with {Slot=98,TemplateId=other};
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,sameGroup,items.GetPotion(other)!,now+1799999));
        Check.True(LocalPotionRules.Plan(f.Account,f.Assets,sameGroup,items.GetPotion(other)!,now+1800000)
            .Character.Gameplay.AmplificationPotion!.ExpiresAtMilliseconds==now+3600000);
        var templates=new Templates();var catalog=new Catalog();
        bool Succeeds(LocalEquipmentCraftMethod method,int draw)
        {
            var before=method==LocalEquipmentCraftMethod.Amplify?Replace(f.Assets,Weapon,
                w=>LocalEquipmentCraftRules.WithAttributes(w,w.Attributes with {Reinforcement=10,AmplificationType=3})):f.Assets;
            var plan=LocalEquipmentCraftRules.Plan(f.Account,before,Command(before,method),catalog,templates,draw);
            LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,templates);
            return plan.Result.Succeeded;
        }
        var amplification=LocalEquipmentCraftCatalog.ParseUpgradeRules(
            provider.ReadText("etc/amplifyupgrade.etc",1048576),"amplify",Hash,true);
        catalog.Cost=catalog.Cost with {FailureWeight=amplification.Rows[10].OtherFailure};
        Check.Equal(60000,catalog.Cost.FailureWeight);
        Check.True(!Succeeds(LocalEquipmentCraftMethod.Amplify,58999)&&Succeeds(LocalEquipmentCraftMethod.Amplify,59000));
        catalog.Cost=catalog.Cost with {FailureWeight=50000};
        Check.True(!Succeeds(LocalEquipmentCraftMethod.Reinforce,49999)&&!Succeeds(LocalEquipmentCraftMethod.Forge,49999));
        await Use(use with {Sequence=2,Slot=99,TemplateId=shortUsual});
        profile=f.Account.Selected!.Gameplay;
        Check.Equal(now+180000,profile.PotionCooldowns["group:351"]);
        Check.Equal(now+1800000,profile.PotionCooldowns["group:352"]);
        Check.True(!Succeeds(LocalEquipmentCraftMethod.Reinforce,46999)&&Succeeds(LocalEquipmentCraftMethod.Reinforce,47000));
        Check.True(!Succeeds(LocalEquipmentCraftMethod.Forge,49999));
        catalog.Cost=catalog.Cost with {FailureWeight=500};
        Check.True(Succeeds(LocalEquipmentCraftMethod.Amplify,0));
        catalog.Cost=catalog.Cost with {FailureWeight=50000};
        var command=new LocalEquipmentCraftCommand(3,LocalEquipmentCraftMethod.Reinforce,0,Item(f.Assets,Weapon).Slot,Weapon,
            MaterialSlot:(short)Item(f.Assets,Bead).Slot);
        bool Device(LocalEquipmentTicketDefinition ticket,int draw)
        {
            var rules=new Catalog{Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty.Add(Bead,ticket)};
            return LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command,rules,templates,draw).Result.Succeeded;
        }
        var portable=new LocalEquipmentTicketDefinition(Bead,LocalEquipmentTicketKind.PortableReinforce,0,[],Hash)
            {MinimumEquipmentLevel=60,MaximumEquipmentLevel=60,MaximumStage=0,TargetIds=[Weapon],SuccessBonus=30000};
        Check.True(!Device(portable,31999)&&Device(portable,32000));
        var fixedTicket=new LocalEquipmentTicketDefinition(Bead,LocalEquipmentTicketKind.Reinforce,10,[],Hash){ChancePercent=90};
        Check.True(Device(fixedTicket,89999)&&!Device(fixedTicket,90000));
        await f.Save(f.Account.Selected! with {Gameplay=profile with
            {ReinforcementPotion=new(3000,now-1),AmplificationPotion=new(1000,now-1)}});
        Check.True(!Succeeds(LocalEquipmentCraftMethod.Amplify,49999)&&!Succeeds(LocalEquipmentCraftMethod.Reinforce,49999));
    }
}
