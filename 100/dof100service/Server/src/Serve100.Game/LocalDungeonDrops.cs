using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDungeonDropReward(uint Gold,LocalItemTemplate? Template=null,uint QualitySeed=0,ushort Durability=0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalSpecialTemplate? Artifact {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangGround? Weiyang {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte Reinforcement {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte AmplificationType {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ushort AmplificationValue {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsGold=>Template is null&&Artifact is null&&Weiyang is null;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMythologyState? Mythology {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? ExpiresAt {get;init;}
    // Zero retains the original one-item receipt grammar. Explicit counts are
    // validated against the item template so PVF-native stack quantities are
    // preserved without a server-owned quantity range.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint StackCount {get;init;}
    // A PVF [dungeon] / [dungeon item difficulty] stackable row is a Boss
    // ground reward. Keep its qualification explicit so it cannot be
    // confused with the separate Oculus weekly material policy or ordinary
    // monster-card quantities. Equipment rows use the ordinary one-item
    // ground shape because they need a quality seed and durability.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PvfDungeonReward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool GoldenSand {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public uint ItemCount=>StackCount==0?1:StackCount;
}
public interface ILocalDungeonDropCatalog
{
    string Hash { get; }
    ILocalDungeonLuckPolicy? LuckPolicy=>null;
    ILocalDungeonFirstHuntPolicy? FirstHuntPolicy=>null;
    ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster);
    LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character)
        =>new(Roll(run,actor,monster));
    LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character,LocalDungeonFirstHuntProof? firstHunt)
        =>Plan(run,actor,monster,character);
}
// Additional item-producing ground sources share the prepared monster's
// restriction. This does not govern quest grants or clear/card entitlements.
public interface ILocalDungeonItemDropRestrictionCatalog
{
    bool RestrictsItems(LocalDungeonMonster monster);
}
/// <summary>PVF object-drop channel.  It is separate from monster drops so a
/// passive-object report cannot be mistaken for a generated monster actor.
/// Implementations must return an empty array when the frozen room has no
/// native object source.</summary>
public interface ILocalDungeonObjectDropCatalog
{
    string Hash { get; }
    bool SupportsObject(LocalDungeonState run,LocalDungeonRoom room,uint objectCode)=>false;
    ImmutableArray<LocalDungeonDropReward> RollObject(LocalDungeonState run,LocalDungeonRoom room,uint objectCode);
}
// A ground object is a frozen reward qualification. Inventory UID allocation belongs to the pickup transaction.
public sealed record LocalDungeonGroundDrop(uint ObjectKey,byte RoomX,byte RoomY,ushort MonsterActor,
    ushort OwnerActorKey,string DeathKey,LocalDungeonDropReward Reward)
{
    public ushort SceneSlot { get; init; }
}
public sealed record LocalDungeonPickupCommand(uint ObjectKey,ImmutableArray<byte> CompleteBody) : SessionCommand;
public enum LocalDungeonPickupStatus { Accepted,Replay,Rejected }
public sealed record LocalDungeonPickupOutcome(LocalDungeonPickupStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,LocalDungeonGroundDrop? Drop=null,
    LocalAssetGrantResult? Granted=null,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<LocalAssetGrantResult> GrantedRows {get;init;}=[];
    public LocalSpecialAsset? SpecialGranted {get;init;}
    public LocalWeiyangRow? WeiyangGranted {get;init;}
    public LocalTalismanState? Talismans {get;init;}
    public ushort? RuneSlot {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null
        ?Talismans is {} inventory?[Account,Assets,Run,inventory]:[Account,Assets,Run]:[];
}
public sealed record LocalDungeonPickupSource(string Key,long Revision,string Digest);
public sealed record LocalDungeonPickupReceiptInput(string Version,string Account,Guid OwnerGuid,long Epoch,
    ushort Character,Guid RunId,uint Dungeon,byte Maze,uint MapId,LocalDungeonGroundDrop Drop,
    string DropRuleHash,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? DeathInput,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? DeathResult,string Body)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonPickupSource? Source {get;init;}
}
public sealed record LocalDungeonPickupReceiptResult(LocalDungeonGroundDrop Drop,ushort DestinationSlot)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? WeiyangIdentity {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalExileRuneGrant> ExileRunes {get;init;}
}

public static class LocalDungeonDropRules
{
    public const int MaximumDropsPerDeath=16;
    public const string PickupVersion="local100-ground-pickup/v2";
    private const string LegacyPickupVersion="local100-ground-pickup/v1";
    public static uint ObjectKey(ushort actor,int index)
    {
        if(actor is <402 or ushort.MaxValue || index is <0 or >=MaximumDropsPerDeath)
            throw new InvalidDataException("Ground object identity is outside the generated actor space");
        return ((uint)actor<<16)|checked((uint)(index+1));
    }
    public static void ValidateReward(LocalDungeonDropReward reward)
    {
        if(reward is null)throw new InvalidDataException("Ground reward is absent");
        if(reward.GoldenSand&&reward is not {PvfDungeonReward:true,Template.TemplateId:LocalGoldenSandDrops.Sand,StackCount:1})
            throw new InvalidDataException("Golden sand requires one event material");
        if(reward.Weiyang is {} special)
        {
            if(!special.Valid||reward!=new LocalDungeonDropReward(0){Weiyang=special})
                throw new InvalidDataException("Invalid Weiyang ground reward");
            return;
        }
        if(!LocalItemAmplificationRules.Complete(reward.AmplificationType,reward.AmplificationValue)
            ||reward.AmplificationType!=0&&(reward.Reinforcement!=0||reward.Artifact is not null
                ||reward.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)))
            throw new InvalidDataException("Ground amplification requires a complete ordinary equipment result without random reinforcement");
        if(reward.Reinforcement>31||reward.Reinforcement!=0&&(reward.Artifact is not null
            ||reward.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)))
            throw new InvalidDataException("Ground reinforcement requires a supported ordinary equipment core");
        if(reward.Artifact is {} artifact)
        {
            if(artifact.Kind!=LocalSpecialItemKind.PetArtifact||!LocalSpecialAssetsRules.ValidTemplate(artifact)
                ||artifact.ResourceExpiration is not null||artifact.RelativeLifetimeSeconds!=0||artifact.DailyDeletion||artifact.WeeklyDeletionDay is not null
                ||reward.Template is not null||reward.Gold!=0||reward.StackCount!=0||reward.PvfDungeonReward
                ||reward.Mythology is not null||reward.ExpiresAt is not null||reward.Durability!=artifact.MaximumDurability
                ||reward.QualitySeed is 0 or >=999999999)
                throw new InvalidDataException("Ground artifact lacks its complete permanent acquisition shape");
            return;
        }
        if(reward.Template is {} timed&&HasLifetime(timed)&&!TimedSource(reward))
            throw new InvalidDataException("Timed ground item requires the complete supported acquisition policy");
        if(reward.ExpiresAt is {} expiry&&(expiry is <=0 or >int.MaxValue
            ||!TimedSource(reward)||reward.Template!.ResourceExpiration is {} end&&expiry>end))
            throw new InvalidDataException("Ground expiration lacks its complete timed stackable source");
        if(reward.PvfDungeonReward)
        {
            if(reward.Gold!=0||reward.QualitySeed!=0||reward.Durability!=0||reward.Mythology is not null
                ||reward.StackCount==0||reward.Template is not {Kind:LocalItemKind.Stackable} pvfTemplate
                ||!LocalItemRules.ValidTemplate(pvfTemplate)||reward.StackCount>pvfTemplate.StackLimit)
                throw new InvalidDataException("PVF dungeon reward has an invalid stack or template");
            return;
        }
        if(reward.StackCount!=0)
        {
            if(reward.Gold!=0||reward.QualitySeed!=0||reward.Durability!=0||reward.Mythology is not null
                ||reward.Template is not {Kind:LocalItemKind.Stackable} stackable
                ||!LocalItemRules.ValidTemplate(stackable)||stackable.CashPackage||stackable.CashPackageReward
                ||stackable.PvfGiftItem||stackable.FateCollection||stackable.AccountCommonInventory
                ||reward.StackCount>stackable.StackLimit)
                throw new InvalidDataException("Explicit stack quantity lacks a supported ground policy");
            return;
        }
        if(reward.Template is null)
        {
            if(reward.Gold==0 || reward.QualitySeed!=0 || reward.Durability!=0)
                throw new InvalidDataException("Ground gold qualification is invalid");
            return;
        }
        var template=reward.Template;
        // A zero stack field is the native one-item grammar.  The old local
        // validator special-cased two awakening-material IDs here, which
        // rejected every other PVF stackable using the same wire shape.
        if(template.Kind==LocalItemKind.Stackable)
        {
            if(reward.Gold!=0||reward.QualitySeed!=0||reward.Durability!=0||reward.Mythology is not null
                ||!LocalItemRules.ValidTemplate(template)||template.CashPackage||template.CashPackageReward
                ||template.PvfGiftItem||template.FateCollection||template.AccountCommonInventory)
                throw new InvalidDataException("Stackable ground item has an invalid native shape");
            return;
        }
        if(reward.Gold!=0 || !LocalItemRules.ValidTemplate(template)||!LocalMythologyRules.Valid(template,reward.Mythology)
            || template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
            || reward.Durability>template.MaximumDurability
            || reward.QualitySeed is 0 or >=999999999)
            throw new InvalidDataException("Ground item requires a complete supported ordinary reward");
    }
    public static bool HasLifetime(LocalItemTemplate template)=>template.ResourceExpiration is not null
        ||template.RelativeLifetimeSeconds>0||template.DailyDeletion||template.WeeklyDeletionDay is not null
        ||template.FatigueTimeMonthlyDeletion;
    private static bool TimedSource(LocalDungeonDropReward reward)=>reward.PvfDungeonReward
        &&reward.Template is {Kind:LocalItemKind.Stackable,PvfGiftItem:true} template&&HasLifetime(template)
        &&!template.AccountCommonInventory&&!template.AccountAfterFirstTrade&&!template.CashPackage
        &&!template.CashPackageReward&&!template.FateCollection&&!template.PetConsumable;

    public static ImmutableArray<LocalDungeonGroundDrop> Freeze(LocalDungeonState run,LocalDungeonRoom room,
        ushort actor,ushort ownerActorKey,ImmutableArray<LocalDungeonDropReward> rewards,DateTimeOffset? now=null,bool passive=false)
    {
        if(rewards.IsDefault || rewards.Length>MaximumDropsPerDeath || ownerActorKey is 0 or ushort.MaxValue)
            throw new InvalidDataException("Ground reward owner or capacity is invalid");
        var when=now??DateTimeOffset.UtcNow;
        var selected=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        foreach(var candidate in rewards)
        {
            ValidateReward(candidate);var reward=candidate;
            if(TimedSource(reward))
            {
                // Freeze the acquisition deadline once with the death fact.
                // An expired selection is empty; never reroll its weight or
                // extend a stored deadline during pickup/replay/reconnect.
                if((reward.ExpiresAt??reward.Template!.ResourceExpiration) is {} expiry&&expiry<=when.ToUnixTimeSeconds())continue;
                reward=reward with {ExpiresAt=reward.ExpiresAt??LocalGiftBoxRules.Grant(reward.Template!,reward.ItemCount,when).Attributes.ExpiresAt};
            }
            selected.Add(reward);
        }
        if(run.NextGroundSlot<1 || (long)run.NextGroundSlot+selected.Count>ushort.MaxValue)
            throw new InvalidDataException("This run has exhausted its ground scene slots");
        string deathKey=passive?LocalDungeonCombatRules.PassiveKey(run,room,actor):LocalDungeonCombatRules.DeathKey(run,room,actor);
        return selected.Select((reward,index)=>
        {
            if(LocalWisdomRules.Supported(run.Definition?.Id)&&reward.Template is {TemplateId:490020105,WeeklyDeletionDay:4} template)
                reward=reward with {ExpiresAt=reward.ExpiresAt??LocalGiftBoxRules.Grant(template,reward.ItemCount,now??DateTimeOffset.UtcNow).Attributes.ExpiresAt};
            ValidateReward(reward);
            return new LocalDungeonGroundDrop(ObjectKey(actor,index),room.X,room.Y,actor,ownerActorKey,deathKey,reward)
                {SceneSlot=checked((ushort)(run.NextGroundSlot+index))};
        }).ToImmutableArray();
    }
    public static void ValidateDrops(LocalDungeonState run,LocalDungeonRoom room,ushort actor,ushort ownerActorKey,
        ImmutableArray<LocalDungeonGroundDrop> drops,bool passive=false)
    {
        if(drops.IsDefault || drops.Length>MaximumDropsPerDeath || ownerActorKey is 0 or ushort.MaxValue)
            throw new InvalidDataException("Committed ground reward collection is unavailable");
        string deathKey=passive?LocalDungeonCombatRules.PassiveKey(run,room,actor):LocalDungeonCombatRules.DeathKey(run,room,actor);
        var slots=new HashSet<ushort>();
        for(int i=0;i<drops.Length;i++)
        {
            var drop=drops[i];
            if(drop is null || drop.ObjectKey!=ObjectKey(actor,i) || drop.RoomX!=room.X || drop.RoomY!=room.Y
                || drop.MonsterActor!=actor || drop.OwnerActorKey!=ownerActorKey || drop.DeathKey!=deathKey
                || drop.SceneSlot is 0 or ushort.MaxValue || !slots.Add(drop.SceneSlot))
                throw new InvalidDataException("Committed ground object differs from its generated death qualification");
            ValidateReward(drop.Reward);
            if(drop.Reward.Weiyang is not null&&(passive||run.Definition?.WeiyangDrops is null))
                throw new InvalidDataException("Weiyang pickup has no first-floor origin");
            if(TimedSource(drop.Reward)&&drop.Reward.ExpiresAt is null)
                throw new InvalidDataException("Committed timed ground item lacks its frozen deadline");
        }
    }
    internal sealed record GroundOrigin(ImmutableArray<LocalDungeonGroundDrop> Drops,string DropRuleHash,LocalRewardReceipt Receipt);
    internal static GroundOrigin ReadCommittedGroundOrigin(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room,ushort actor)
    {
        if(!room.PassiveObjectCodes.IsDefault&&room.PassiveObjectCodes.Contains((uint)actor))
        {
            // The passive reader independently validates the complete source,
            // unique frozen room identity, version and any quest grants. Old
            // v1 drop keys were aliases; the actual authority is this receipt.
            var passive=LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,actor)
                ??throw new InvalidDataException("A committed passive ground source is missing");
            return new(passive.Drops,passive.DropRuleHash,assets.Receipts[LocalDungeonCombatRules.PassiveKey(run,room,actor)]);
        }
        var monster=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
        return new(monster.Drops,monster.DropRuleHash,assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)]);
    }
    public static bool BodyMatches(LocalDungeonPickupCommand command)=>!command.CompleteBody.IsDefault
        && command.CompleteBody.Length==20 && command.CompleteBody[4]==0
        && BinaryPrimitives.ReadUInt32LittleEndian(command.CompleteBody.AsSpan())==command.ObjectKey;
    public static string PickupKey(LocalDungeonState run,LocalDungeonRoom room,uint objectKey)
        =>$"dungeon-pickup:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}:{objectKey}";
    internal static string DeathDigest(LocalRewardReceipt receipt)=>Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(receipt.Key+"\n"+receipt.Input+"\n"+receipt.Result)));

    public static string PickupInput(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonGroundDrop drop,string dropRuleHash,LocalRewardReceipt deathReceipt,
        LocalDungeonPickupCommand command,LocalRewardReceipt? previous=null)
    {
        // The original v1 writer always emitted Version first. This only selects
        // the encoding. ReadPickupReceipt compares the entire canonical input.
        bool legacy=previous?.Input.StartsWith("{\"Version\":\""+LegacyPickupVersion+"\",",StringComparison.Ordinal)==true;
        return JsonSerializer.Serialize(new LocalDungeonPickupReceiptInput(legacy?LegacyPickupVersion:PickupVersion,
            account.Account,account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,run.Definition!.Id,
            run.Definition.MazeIndex,room.MapId,drop,dropRuleHash,legacy?deathReceipt.Input:null,legacy?deathReceipt.Result:null,
            Convert.ToBase64String(command.CompleteBody.AsSpan()))
        {
            // A legacy passive drop can carry a monster alias in Drop.DeathKey.
            Source=legacy?null:new(deathReceipt.Key,deathReceipt.Revision,DeathDigest(deathReceipt))
        });
    }
    internal static LocalAssetGrantResult? ReadPickupReceipt(LocalRewardReceipt receipt,string key,string input,
        LocalDungeonGroundDrop drop,long revision,out ImmutableArray<LocalExileRuneGrant> runes,
        (LocalDungeonPickupReceiptResult Result,string Json)? prepared=null)
    {
        runes=default;
        if(receipt.Key!=key || receipt.Input!=input || receipt.Revision<=0 || receipt.Revision>revision)
            throw new InvalidDataException("Pickup conflicts with its permanent complete-input receipt");
        LocalDungeonPickupReceiptResult result;
        string canonical;
        if(prepared is {} fresh)
        {
            // The exact immutable result encoded by this pickup. The store must
            // return that complete text, even on first use. Replay decodes its own.
            (result,canonical)=fresh;
        }
        else
        {
            try{result=JsonSerializer.Deserialize<LocalDungeonPickupReceiptResult>(receipt.Result)
                ??throw new InvalidDataException("Pickup receipt result is absent");}
            catch(JsonException error){throw new InvalidDataException("Pickup receipt result is malformed",error);}
            canonical=JsonSerializer.Serialize(result);
        }
        if(result.Drop!=drop || receipt.Result!=canonical || receipt.Grants.IsDefault)
            throw new InvalidDataException("Pickup receipt differs from the frozen ground reward");
        if(!result.ExileRunes.IsDefault)
        {
            if(!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefault||result.WeiyangIdentity is not null)
                throw new InvalidDataException("Rune pickup cannot include an additional ordinary grant");
            LocalExileRunePickup.Validate(result.ExileRunes,result.DestinationSlot,drop);
            runes=result.ExileRunes;
            return null;
        }
        if(drop.Reward.Artifact is {} artifact)
        {
            if(!receipt.Grants.IsEmpty||receipt.SpecialGrants.IsDefault||receipt.SpecialGrants.Length!=1)
                throw new InvalidDataException("Artifact pickup receipt lacks its special grant");
            var actual=receipt.SpecialGrants[0];
            LocalSpecialAssetsRules.Validate(new(receipt.SpecialGrants));
            var expected=LocalGiftSpecialRewards.Artifact(artifact,DateTimeOffset.UnixEpoch,drop.Reward.QualitySeed);
            var pending=new LocalSpecialAsset(Guid.Empty,artifact,7,result.DestinationSlot,expected.Attributes,
                expected.Core153,Artifact:expected.Artifact);
            if(actual.Template!=artifact||actual.Location!=7||actual.Slot!=result.DestinationSlot
                ||actual.Slot is <160 or >215||actual.Attributes.QualitySeed!=drop.Reward.QualitySeed
                ||actual.Attributes.Durability!=drop.Reward.Durability||actual.Attributes.ExpiresAt is not null
                ||!LocalSpecialReceiptRules.MatchesAcquisition(pending,receipt.SpecialGrants))
                throw new InvalidDataException("Artifact pickup receipt differs from its frozen ground source");
            return null;
        }
        if(!receipt.SpecialGrants.IsDefault)throw new InvalidDataException("Ordinary pickup contains a special grant");
        if(drop.Reward.Weiyang is {} special)
        {
            if(!receipt.Grants.IsEmpty||!special.Accepts(result.DestinationSlot)
                ||!Guid.TryParseExact(result.WeiyangIdentity,"N",out var id)||id==Guid.Empty)
                throw new InvalidDataException("Weiyang pickup receipt differs from its frozen reward");
            return null;
        }
        if(result.WeiyangIdentity is not null)throw new InvalidDataException("Unexpected Weiyang pickup identity");
        if(drop.Reward.Template is null)
        {
            if(result.DestinationSlot!=0 || !receipt.Grants.IsEmpty)
                throw new InvalidDataException("Gold pickup receipt contains an item grant");
            return null;
        }
        if(receipt.Grants.IsEmpty || receipt.Grants[0] is not {} granted || granted.Slot!=result.DestinationSlot)
            throw new InvalidDataException("Pickup receipt lacks its actual committed inventory identity");
        HashSet<Guid>? ids=receipt.Grants.Length>1?new(receipt.Grants.Length):null;
        HashSet<ushort>? slots=receipt.Grants.Length>1?new(receipt.Grants.Length):null;
        ulong total=0;
        foreach(var row in receipt.Grants)
        {
            if(row is null||row.InstanceId==Guid.Empty||row.TemplateId!=drop.Reward.Template.TemplateId
                ||row.Granted==0||!LocalMedalInventory.GrantDestination(drop.Reward.Template,row.Location,row.Slot)
                ||ids is not null&&(!ids.Add(row.InstanceId)||!slots!.Add(row.Slot)))
                throw new InvalidDataException("Pickup receipt lacks its actual committed inventory identity");
            total+=row.Granted;
        }
        if(total!=drop.Reward.ItemCount)
            throw new InvalidDataException("Pickup receipt lacks its actual committed inventory identity");
        return granted;
    }
    // A death can pre-grant quest items (honey, quest receipts) in the same
    // transaction that freezes ordinary ground drops. Those grant rows only
    // fence the quest-item owner; an ordinary ground reward is still pickup
    // owned unless the exact ground template was already granted. Both source
    // readers validate the actual receipt key first, including the legacy
    // passive v1 alias whose drop row keeps the monster-style death key.
    public static bool DeathQualificationInvalid(LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonGroundDrop drop,LocalRewardReceipt deathReceipt,long assetsRevision)
        => deathReceipt.Revision>assetsRevision
            ||deathReceipt.Key!=drop.DeathKey
                &&deathReceipt.Key!=LocalDungeonCombatRules.PassiveKey(run,room,drop.MonsterActor)
            ||drop.Reward.Template is {} template&&!deathReceipt.Grants.IsDefault
                &&deathReceipt.Grants.Any(grant=>grant.TemplateId==template.TemplateId);
}

/// <summary>Consumes a committed ground qualification once through the same owner and actual asset transaction.</summary>
public sealed class LocalDungeonPickupExecutor(ILocalAssetsStore store,ICommandExecutor inner,TimeProvider? time=null,
    ILocalTalismanCatalog? talismans=null,Func<uint,bool>? isWhite=null) : ICommandExecutor
{
    private readonly TimeProvider _time=time??TimeProvider.System;
    // A held pickup key can target the same live drop on every request. Only
    // reject a proven lack of room; never grant from this check. Any potential
    // stack (including a shortcut) still goes through the complete planner.
    private static bool ConsumablesFull(LocalAssetsSnapshot assets,LocalDungeonDropReward reward)
    {
        if(reward.Template is not {} item || !LocalItemQuickSlots.PreferOnGrant(item)
            ||item.TemplateId==LocalExileRunePickup.Box||LocalSharedMaterialRules.TrySlot(item.TemplateId,out _)
            ||LocalMedalInventory.Dedicated(item))return false;
        // A full page still falls back to the six quick positions, which can also hold a weapon.
        int last=LocalItemRules.BagLastSlot(item,assets),free=last-item.FirstBagSlot+1+6;
        if(assets.Items.Length+assets.Weapons.Length<free)return false;
        foreach(var row in assets.Items)
        {
            if(row.Location!=0)continue;
            if(row.Template.TemplateId==item.TemplateId&&row.Count<item.StackLimit)return false;
            if(LocalItemQuickSlots.Slot(row.Slot)||row.Slot>=item.FirstBagSlot&&row.Slot<=last)free--;
        }
        foreach(var weapon in assets.Weapons)
            if(weapon.Location==0&&LocalItemQuickSlots.Slot(weapon.Slot))free--;
        return free==0;
    }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDungeonPickupCommand pickup)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason)=>new("LocalDungeonPickup",
            new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Rejected,account,assets,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId) || !run.Current(account) || run.Phase!=LocalDungeonPhase.Ready
            || run.RunId==Guid.Empty || run.Death is not null || account.Selected is not {Gameplay.Initialized:true} character
            || character.Gameplay.Progression.Hp==0 || !LocalDungeonDropRules.BodyMatches(pickup))
            return Reject("Pickup requires a living current loaded player and complete native input");
        // Quests 8720 and 12171 keep the base scene in run.Room. Pickups belong
        // to the loaded combat layer that produced their death receipts.
        var room=run.Definition?.Id is LocalWeiyangStory.Dungeon or 100000196?LocalWisdomStory.Room(run):run.Room??run.Definition!.Start;
        if(!run.InitializedRooms.Contains((room.X,room.Y)))return Reject("The pickup room was not confirmed loaded");
        try
        {
            string key=LocalDungeonDropRules.PickupKey(run,room,pickup.ObjectKey);
            // A first pickup may plan from the current owner's immutable
            // snapshot. PrepareGameplayChange revalidates the durable owner,
            // revision and complete assets before granting anything. Replays
            // and absent objects still read the actual committed state first.
            ImmutableArray<LocalWeiyangRow> inventory=[];
            if(run.GroundDrops.TryGetValue(pickup.ObjectKey,out var published)&&published.Reward.Weiyang is not null)
            {
                if(store is not ILocalWeiyangCraftStore inventoryStore)return Reject("Missing Weiyang inventory store");
                (inventory,assets)=await inventoryStore.ReadWeiyangRowsAsync(account,true,token);
                if(assets is null)return Reject("Missing native Weiyang inventory");
            }
            else if(assets is null||!assets.Current(account)||published is null||assets.Receipts.ContainsKey(key))
                assets=await store.ReadAssetsAsync(account,token);
            else if(ConsumablesFull(assets,published.Reward))
                return Reject(LocalAssetMutations.DestinationFullReason);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            ushort actor=checked((ushort)(pickup.ObjectKey>>16));
            var source=LocalDungeonDropRules.ReadCommittedGroundOrigin(account,assets,run,room,actor);
            if(source.DropRuleHash is not {Length:64} || !source.DropRuleHash.All(Uri.IsHexDigit))
                return Reject("The ground reward lacks frozen rule provenance");
            var drop=source.Drops.SingleOrDefault(row=>row.ObjectKey==pickup.ObjectKey);
            if(drop is null)return Reject("The object is not a reward of this room's committed ground source");
            // Both source readers validate their actual permanent receipt and
            // quest-grant proof. Such prior grants do not consume ground loot;
            // only an untrusted revision or the same already-granted template
            // fences this ordinary ground reward.
            if(LocalDungeonDropRules.DeathQualificationInvalid(run,room,drop,source.Receipt,assets.Revision))
                return Reject("The death reward qualification has an invalid committed revision or grant");
            assets.Receipts.TryGetValue(key,out var prior);
            string input=LocalDungeonDropRules.PickupInput(account,run,room,drop,source.DropRuleHash,source.Receipt,pickup,prior);
            if(prior is not null)
            {
                var granted=LocalDungeonDropRules.ReadPickupReceipt(prior,key,input,drop,assets.Revision,out var runes);
                LocalTalismanState? currentRunes=null;
                if(!runes.IsDefault)
                {
                    if(store is not ILocalTalismanStore native||!LocalExileRunePickup.Eligible(account,assets,context.Snapshot,run,room,source,drop))
                        return Reject("Missing exile rune source");
                    var (rows,live)=await native.ReadTalismanRowsAsync(account,true,token);
                    if(live is null||!live.Current(account))return Reject("Missing native rune inventory");
                    currentRunes=new(account.OwnerGuid,account.Epoch,character.Id,rows);
                }
                if(run.GroundDrops.TryGetValue(pickup.ObjectKey,out var remaining) && remaining!=drop)
                    return Reject("The published ground object conflicts with its committed source");
                // Historical grants only describe the original result; publish no old snapshot or new asset increment.
                return new("LocalDungeonPickup",new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Replay,
                    account,assets,run,drop,granted){GrantedRows=prior.Grants,Talismans=currentRunes,
                        SpecialGranted=prior.SpecialGrants.IsDefault?null:prior.SpecialGrants.Single()});
            }
            if(!run.GroundDrops.TryGetValue(pickup.ObjectKey,out var current) || current!=drop)
                return Reject("The current ground object is absent or differs from its permanent death receipt");
            if(drop.Reward.GoldenSand&&(store is not ILocalGoldenSandStore||!LocalFestivalCalendar.Active(2403)))
                return Reject("黄金之沙活动未开启。");
            if(drop.Reward.Template?.TemplateId==LocalJoustHunt.Fragment&&!LocalFestivalCalendar.Active(2365))
                return Reject("骑士活动未开启。");
            var raw=LocalMythologyRules.Raw(drop.Reward.Mythology);
            if(drop.Reward.ExpiresAt is {} expiry)
            {
                if(expiry<=_time.GetUtcNow().ToUnixTimeSeconds())return Reject("The frozen ground item has expired");
                raw=raw.IsDefault?new byte[119].ToImmutableArray():raw;
                var core=raw.ToArray();BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)expiry));raw=core.ToImmutableArray();
            }
            if(drop.Reward.Template?.InitialSealed==true)
                raw=(raw.IsDefault?ImmutableArray.CreateRange(new byte[119]):raw).SetItem(13,1);
            if(drop.Reward.Reinforcement!=0)
                raw=(raw.IsDefault?ImmutableArray.CreateRange(new byte[119]):raw).SetItem(10,drop.Reward.Reinforcement);
            if(drop.Reward.AmplificationType!=0)
            {
                var core=raw.IsDefault?new byte[119]:raw.ToArray();
                core[19]=LocalItemAmplificationRules.VisibleType(drop.Reward.AmplificationType);
                BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(20),LocalItemAmplificationRules.VisibleValue(
                    drop.Reward.AmplificationType,drop.Reward.AmplificationValue));raw=core.ToImmutableArray();
            }
            var window=context.DungeonSaves;
            bool exile=talismans is not null&&LocalExileRunePickup.Eligible(account,assets,context.Snapshot,run,room,source,drop);
            // 符石要按库内的行分配格子，先落盘再读。
            if(exile&&window!=null)await window.FlushAsync();
            var rune=exile&&store is ILocalTalismanStore stones
                ?await LocalExileRunePickup.PlanAsync(stones,talismans!,account,drop,token):null;
            ImmutableArray<LocalAssetGrant> grants=rune is null&&drop.Reward.Template is {} template
                ?[new(template,drop.Reward.ItemCount,new(drop.Reward.QualitySeed,drop.Reward.Durability,Reinforcement:drop.Reward.Reinforcement,
                    AmplificationType:drop.Reward.AmplificationType,AmplificationValue:drop.Reward.AmplificationValue,
                    Binding:template.InitialSealed?(byte)1:(byte)0,ExpiresAt:drop.Reward.ExpiresAt){Mythology=drop.Reward.Mythology,InitialAmplification=drop.Reward.AmplificationType!=0},
                    raw)]:[];
            var next=LocalAssetMutations.PlanGroundPickup(account,assets,grants,new(Gold:drop.Reward.Gold));
            ushort slot=grants.IsEmpty?(ushort)0:LocalAssetMutations.Granted(assets,next)[0].Slot;
            ImmutableArray<LocalSpecialAsset> special=default;
            // 只有新拾取的地面奖励进这里，既有收据的重试在上面已返回。
            var nextCharacter=rune is null?LocalTitleQuestRules.Pickup(character,drop.Reward,run.PartyMemberCount,isWhite):character;
            if(drop.Reward.Artifact is {} artifact)
            {
                var gift=LocalGiftSpecialRewards.Artifact(artifact,_time.GetUtcNow(),drop.Reward.QualitySeed);
                var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[gift]);
                special=profile.SpecialAssets.Items.Where(row=>row.InstanceId==Guid.Empty).ToImmutableArray();
                if(special.Length!=1)throw new InvalidDataException("Artifact pickup must create exactly one complete instance");
                slot=special[0].Slot;nextCharacter=character with {Gameplay=profile};
            }
            var weiyang=drop.Reward.Weiyang?.Grant(inventory);
            if(weiyang is not null)slot=weiyang.Slot;
            if(rune is not null)slot=rune.Change.Put[0].Slot;
            var plannedResult=new LocalDungeonPickupReceiptResult(drop,slot)
                {WeiyangIdentity=weiyang?.Identity,ExileRunes=rune?.Grants??default};
            string result=JsonSerializer.Serialize(plannedResult);
            // The replay check above used this exact history. Only the receipt
            // depends on the slot chosen by the already validated asset plan.
            next=LocalReceiptAdditions.Append(next,new(key,input,result){SpecialGrants=special});
            var nextRun=run with {GroundDrops=run.GroundDrops.Remove(pickup.ObjectKey)};
            var write=window!=null&&rune==null&&store is ILocalDungeonSaveStore batch
                ?await batch.PrepareDungeonStepAsync(window,account,assets,nextCharacter,next,null,null,token)
                :drop.Reward.GoldenSand?await ((ILocalGoldenSandStore)store).PrepareGoldenSandAsync(account,assets,nextCharacter,next,drop,token)
                :rune is not null?await ((ILocalTalismanStore)store).PrepareTalismanChangeAsync(account,assets,next,rune.Change,token)
                :drop.Reward.IsGold&&weiyang is null&&ReferenceEquals(nextCharacter,character)
                    ?await store.PrepareDungeonGoldAsync(account,assets,next,token)
                :weiyang is null?await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,next,token)
                :await ((ILocalWeiyangCraftStore)store).PrepareWeiyangChangeAsync(account,assets,next,new([], [weiyang]),token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,next);
                var granted=LocalDungeonDropRules.ReadPickupReceipt(write.ProposedAssets.Receipts[key],key,input,drop,write.ProposedAssets.Revision,
                    out var actual,(plannedResult,result));
                if(rune is null?!actual.IsDefault:actual.IsDefault||!rune.Grants.SequenceEqual(actual))
                    throw new InvalidDataException("Native pickup proof differs from planned runes");
                var success=new CommandEffect("LocalDungeonPickup",new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Accepted,
                    write.ProposedAccount,write.ProposedAssets,nextRun,drop,granted,true)
                    {GrantedRows=write.ProposedAssets.Receipts[key].Grants,WeiyangGranted=weiyang,Talismans=rune?.State,RuneSlot=rune?.Change.Put[0].Slot,
                        SpecialGranted=write.ProposedAssets.Receipts[key].SpecialGrants.IsDefault?null:write.ProposedAssets.Receipts[key].SpecialGrants.Single()});
                return new("LocalDungeonPickup",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Pickup commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Pickup account owner or revision is stale");}
        catch(LocalEntryPersistenceException error){return Reject("Pickup persistence rolled back: "+error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(OverflowException){return Reject("Pickup wallet or quantity exceeds its capacity");}
    }
}
