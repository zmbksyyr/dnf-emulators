using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalPetGrowthDefinition(LocalPetCareDefinition Pet,ImmutableArray<uint> Thresholds,string TableHash);
public interface ILocalPetGrowthCatalog { LocalPetGrowthDefinition? Get(uint template); }
public sealed record LocalPetGrowthNotification(byte Level,byte Mode,uint Experience);
public sealed record LocalPetGrowthPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonState Run,
    ushort Actor,long Now,ILocalPetGrowthCatalog Catalog,LocalPetGrowthNotification Notification);

public static class LocalPetGrowthRules
{
    // Explicit 90CN reference policy; this is NOT an observed 100-server fatigue formula.
    public const string Policy="90CN-room-clear-1-v1";
    public static string Key(LocalDungeonState run,LocalDungeonRoom room)=>$"pet-room-growth:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}";
    public static void ValidateDefinition(LocalPetGrowthDefinition definition)
    {
        var p=definition.Pet;var t=definition.Thresholds;
        bool known=p.QuestForm?p is {TemplateId:>0,SpeciesId:>0,StartLevel:>=1 and <=50,MaximumLevel:50}:
            p is {TemplateId:100330838,SpeciesId:258,StartLevel:1,MaximumLevel:20,PermissionLevel:1,OverskillLevel:20};
        if(!known
            ||t.IsDefault||t.Length!=55||t[0]==0||t.Any(x=>x>int.MaxValue)||!t.Zip(t.Skip(1)).All(x=>x.First<x.Second)
            ||!new[]{p.EquipmentHash,p.SpeciesHash,p.CommonHash,definition.TableHash}.All(h=>h.Length==64&&h.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Pet growth resource is outside the prepared pet progression table");
    }
    public static byte Level(LocalPetGrowthDefinition definition,uint experience)
    {
        ValidateDefinition(definition);byte level=1;
        while(level<definition.Pet.MaximumLevel&&experience>=definition.Thresholds[level-1])level++;
        return level;
    }
    private static LocalSpecialAsset? Target(LocalAccountSnapshot account,ILocalPetGrowthCatalog catalog,long now)
    {
        if(now<=0||account.Selected is not {} character)return null;
        var target=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==26);
        if(target?.Pet is not {} pet||catalog.Get(target.Template.TemplateId) is not {} definition)return null;
        ValidateDefinition(definition);
        if(target.Template.ResourceHash!=definition.Pet.EquipmentHash||target.Template.Kind!=LocalSpecialItemKind.Pet
            ||pet.NativeSerial==0||pet.ModeFlag!=0||pet.Evolution!=0||pet.EvolutionProgress!=0||pet.Level<1
            ||pet.Level>=definition.Pet.MaximumLevel||pet.Level!=Level(definition,pet.Exp)
            ||target.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000
            ||target.Template.ResourceExpiration is {} end&&end<=now/1000)return null;
        // A live, resource-matched clock is required; a paused or stale clock
        // must not turn an obsolete integer satiety value into growth eligibility.
        if(pet.SatietyClock is not {} clock||clock.Owner!=account.OwnerGuid||clock.Epoch!=account.Epoch
            ||clock.Mode!=LocalPetClockMode.Spending||clock.ResourceHash!=definition.Pet.CommonHash
            ||clock.SpendSeconds!=definition.Pet.SpendSeconds||clock.RecoverSeconds!=definition.Pet.RecoverSeconds
            ||clock.Maximum!=definition.Pet.MaximumSatiety||LocalPetCareRules.Value(clock,now)<=0)return null;
        return target;
    }
    private static bool Scene(LocalAccountSnapshot account,LocalDungeonState run)=>account.Phase==LocalEntryPhase.TownReady
        &&account.Selected is {Gameplay.Initialized:true,Gameplay.Progression.Hp:>0}
        &&run.Current(account)&&run.RunId!=Guid.Empty&&run.Phase==LocalDungeonPhase.Ready&&run.Death is null&&!run.InCinematicLayer
        &&run.Definition is {Tournament:null,UsesOrdinaryRewards:true}&&run.Room is {} room
        &&run.InitializedRooms.Contains((room.X,room.Y))&&!run.ClearedRooms.Contains((room.X,room.Y));
    public static LocalPetGrowthPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter changed,
        LocalAssetsSnapshot next,LocalDungeonState run,ushort actor,long now,ILocalPetGrowthCatalog catalog)
    {
        if(Qualify(account,before,changed,next,run,actor,now,catalog) is not {} growth)return null;
        return new(growth.Character,LocalReceiptAdditions.Append(next,growth.Receipt),run,actor,now,catalog,growth.Notification);
    }

    private static (LocalCharacter Character,LocalRewardReceipt Receipt,LocalPetGrowthNotification Notification)? Qualify(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter changed,
        LocalAssetsSnapshot next,LocalDungeonState run,ushort actor,long now,ILocalPetGrowthCatalog catalog)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        if(!Scene(account,run)||run.Room is not {} room||before.Receipts.ContainsKey(Key(run,room))
            ||run.DeadActors.Contains(actor)||!LocalDungeonCombatRules.RoomCleared(run with {DeadActors=run.DeadActors.Add(actor)},room)
            ||Target(account,catalog,now) is not {} target)return null;
        RequireDeath(account,before,next,run,room,actor);
        var definition=catalog.Get(target.Template.TemplateId)!;var pet=target.Pet!;
        // 本服礼包新实例从 Lv1/0 起步。首次真实清房按 CRE 起始等级补足累计门槛，保留更高的原有经验。
        uint floor=definition.Pet.StartLevel<=1?0:definition.Thresholds[definition.Pet.StartLevel-2];
        uint exp=checked(Math.Max(pet.Exp,floor)+1);byte level=Level(definition,exp);
        var notification=new LocalPetGrowthNotification(level,0,exp);
        var item=target with {Pet=pet with {Level=level,Exp=exp}};
        changed=changed with {Gameplay=changed.Gameplay with {SpecialAssets=changed.Gameplay.SpecialAssets with
            {Items=changed.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?item:x).ToImmutableArray()}}};
        var receipt=new LocalRewardReceipt(Key(run,room),JsonSerializer.Serialize(new {Policy,run.RunId,Actor=actor,
            account.OwnerGuid,account.Epoch,Character=account.Selected!.Id,Pet=target.InstanceId,pet.NativeSerial,
            definition.Pet.EquipmentHash,definition.Pet.SpeciesHash,definition.Pet.CommonHash,definition.TableHash,Now=now}),
            JsonSerializer.Serialize(notification));
        return (changed,receipt,notification);
    }
    private static void RequireDeath(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        LocalDungeonState run,LocalDungeonRoom room,ushort actor)
    {
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        if(before.Receipts.ContainsKey(key)||!next.Receipts.TryGetValue(key,out var receipt)||receipt.Revision!=0)
            throw new InvalidDataException("Pet growth requires a new death in the same transaction");
        // A first-hunt index and its death commit together. The provenance
        // reader must see the same candidate revision on every new fact.
        long revision=checked(before.Revision+1);
        var receipts=next.Receipts;
        foreach(var (added,pending) in LocalReceiptAdditions.Enumerate(before,next))
        {
            if(pending.Revision!=0)throw new InvalidDataException("Pet growth requires uncommitted companion receipts");
            receipts=receipts.SetItem(added,pending with {Revision=revision});
        }
        var view=next with {Revision=revision,Receipts=receipts};
        var completed=run with {DeadActors=run.DeadActors.Add(actor)};
        var result=LocalDungeonCombatRules.ReadCommittedDeath(account,view,completed,room,actor);
        if(!result.RoomCleared)throw new InvalidDataException("Pet growth death did not clear the room");
        // Every other blocking death must already have a durable receipt.
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        for(int i=0;i<room.Monsters.Length;i++)
            if(room.Monsters[i].BlocksRoom&&first+i!=actor&&run.DeadActors.Contains(checked((ushort)(first+i))))
                LocalDungeonCombatRules.ReadCommittedDeath(account,before,run,room,checked((ushort)(first+i)));
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetGrowthPlan plan)
    {
        var baseCharacter=RestoreDetails(plan.Character,account.Selected!);
        var expected=Qualify(account,before,baseCharacter,plan.Assets,plan.Run,plan.Actor,plan.Now,plan.Catalog)
            ??throw new InvalidDataException("Pet growth qualification changed");
        // Growth changes only the equipped pet and this receipt. The enclosing
        // gameplay validation proves the remainder of the asset transition.
        if(expected.Notification!=plan.Notification||!plan.Assets.Receipts.TryGetValue(expected.Receipt.Key,out var saved)
            ||!LocalItemRules.SameReceipt(expected.Receipt,saved)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Pet growth plan changes unrelated pet fields or receipt facts");
    }
}
