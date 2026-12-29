using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public interface ILocalMagicSealCatalog { LocalMagicSealDefinition? GetMagicSeal(uint template); }
public sealed record LocalMagicSealDefinition(uint TemplateId,string ResourceHash,uint GoldCost,
    ImmutableArray<LocalMagicSealTier> Tiers,ImmutableArray<LocalMagicSealWeight> Counts,ImmutableArray<LocalMagicSealQualityBand> QualityBands)
{
    public uint ModificationCost {get;init;}
    public ImmutableArray<LocalMagicSealTier> ModificationTiers {get;init;}=[];
}
public sealed record LocalMagicSealWeight(int Value,int Weight);
public sealed record LocalMagicSealTier(int Type,int Weight,int MinimumCount,int MaximumCount,int MinimumQuality,int MaximumQuality,
    ImmutableArray<LocalMagicSealGroup> Groups);
public sealed record LocalMagicSealGroup(int Weight,ImmutableArray<LocalMagicSealWeight> Options);
public sealed record LocalMagicSealQualityBand(double Minimum,double Maximum,int Weight);
public sealed record LocalMagicSealOption(byte Id,byte FirstRatio,byte SecondRatio);
public sealed record LocalMagicSealModification(byte Index,byte Seed,LocalMagicSealOption Option,uint GoldCost);
public sealed record LocalMagicSealState(LocalMagicSealOption First,LocalMagicSealOption? Second,LocalMagicSealOption? Third,
    byte Seed,uint GoldCost,string ResourceHash,int PolicyVersion=1)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<LocalMagicSealOption> Options=>new[]{First,Second,Third}.OfType<LocalMagicSealOption>();
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalMagicSealModification? Modification {get;init;}
}
public sealed record LocalMagicSealCommand(ushort Seq,ushort Slot,ushort ScrollSlot) : LocalCommerceCommand(Seq);
public sealed record LocalMagicSealModifyCommand(ushort Seq,ushort Slot,byte Index) : LocalCommerceCommand(Seq);

/// <summary>PVF inputs with an explicitly provisional server sampling policy (version 1).</summary>
public static class LocalMagicSealRules
{
    // 背包直接解封不需要房间商人；赛丽亚的词条变换和卷轴不走此入口。
    public static bool CanUnsealInDungeon(LocalCommerceCommand command,LocalAccountSnapshot account,
        LocalDungeonState? run,LocalTownRecovery? recovery)
        =>command is LocalMagicSealCommand {ScrollSlot:ushort.MaxValue}
            && LocalAssetsRules.CanExchangeInDungeon(account,run,recovery);

    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMagicSealCommand request,
        ILocalMagicSealCatalog catalog,Func<int,int>? random=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        if(request.ScrollSlot!=ushort.MaxValue)throw new InvalidDataException("Magic-seal scroll mode is not supported");
        var row=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0 && x.Slot==request.Slot)
            ??throw new InvalidDataException("Magic-seal equipment slot is empty");
        RequireSource(row);
        if(row.Slot>LocalItemRules.BagLastSlot(row,before))throw new InvalidDataException("Magic-seal source is outside opened bag capacity");
        var definition=catalog.GetMagicSeal(row.Template.TemplateId)??throw new InvalidDataException("Magic-seal PVF definition is unavailable");
        if(definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash || definition.GoldCost==0)
            throw new InvalidDataException("Magic-seal resource identity or price is invalid");
        if(before.Gold<definition.GoldCost)throw new InvalidDataException("Insufficient gold for magic-seal removal");
        var state=Roll(definition,random??RandomNumberGenerator.GetInt32);
        var next=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==row.InstanceId
            ?x with {Attributes=x.Attributes with {MagicSeal=state}}:x)) with {Gold=before.Gold-definition.GoldCost};
        ValidateTransition(account,before,account.Selected!,next);
        return next;
    }

    public static LocalAssetsSnapshot Modify(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMagicSealModifyCommand request,
        ILocalMagicSealCatalog catalog,Func<int,int>? random=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var rows=LocalItemRules.All(before);
        var row=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
        if(row is null||row.Count!=1||row.InstanceId==Guid.Empty||row.Slot>LocalItemRules.BagLastSlot(row,before)
            ||!LocalEquipmentCraftRules.Available(row)||row.Attributes.MagicSeal is not {} original)
            throw new InvalidDataException("Magic-seal modification requires unlocked, unsealed bag equipment");
        ValidateState(row);
        var options=original.Options.ToArray();
        if(request.Index>=options.Length||original.Modification is {} prior&&prior.Index!=request.Index)
            throw new InvalidDataException("Magic-seal modification must use the selected option");
        var definition=catalog.GetMagicSeal(row.Template.TemplateId);
        if(definition is null||definition.TemplateId!=row.Template.TemplateId||definition.ResourceHash!=row.Template.ResourceHash
            ||definition.ModificationCost==0||definition.ModificationTiers.IsDefaultOrEmpty)
            throw new InvalidDataException("Magic-seal modification parameters are unavailable");
        if(before.Gold<definition.ModificationCost)throw new InvalidDataException("Insufficient gold for magic-seal modification");
        random??=RandomNumberGenerator.GetInt32;
        var excluded=options.Select(o=>o.Id).ToHashSet();
        if(original.Modification is {} active){excluded.Remove(options[active.Index].Id);excluded.Add(active.Option.Id);}
        var tier=Pick(definition.ModificationTiers.Where(t=>t.Groups.Any(g=>g.Weight>0&&g.Options.Any(o=>o.Weight>0
            &&!excluded.Contains((byte)o.Value)))),t=>t.Weight,random);
        var option=DrawOption(definition,tier,excluded,random);
        var change=new LocalMagicSealModification(request.Index,(byte)Draw(256,random),option,definition.ModificationCost);
        var changed=row with {Attributes=row.Attributes with {MagicSeal=original with {Modification=change}}};
        var next=LocalItemRules.WithItems(before,rows.Select(r=>r.InstanceId==row.InstanceId?changed:r))
            with {Gold=before.Gold-change.GoldCost};
        ValidateTransition(account,before,account.Selected!,next);
        return next;
    }
    // This combination of PVF tables is a user-authorized local policy, not a recovered original server algorithm.
    public static LocalMagicSealState Roll(LocalMagicSealDefinition definition,Func<int,int> random)
    {
        var tier=Pick(definition.Tiers,x=>x.Weight,random);
        if(tier.MinimumCount<1 || tier.MaximumCount>3 || tier.MinimumCount>tier.MaximumCount
            || tier.MinimumQuality<0 || tier.MaximumQuality>100 || tier.MinimumQuality>tier.MaximumQuality)
            throw new InvalidDataException("Magic-seal tier bounds are invalid");
        int count=Pick(definition.Counts.Where(x=>x.Value>=tier.MinimumCount && x.Value<=tier.MaximumCount),x=>x.Weight,random).Value;
        var selected=new List<LocalMagicSealOption>();
        for(int index=0;index<count;index++)selected.Add(DrawOption(definition,tier,selected.Select(o=>o.Id).ToHashSet(),random));
        return new(selected[0],count>1?selected[1]:null,count>2?selected[2]:null,checked((byte)Draw(256,random)),
            definition.GoldCost,definition.ResourceHash);
    }
    private static LocalMagicSealOption DrawOption(LocalMagicSealDefinition definition,LocalMagicSealTier tier,
        HashSet<byte> excluded,Func<int,int> random)
    {
        var groups=tier.Groups.Select(g=>g with {Options=g.Options.Where(o=>!excluded.Contains((byte)o.Value)).ToImmutableArray()})
            .Where(g=>g.Options.Any(o=>o.Weight>0));
        var group=Pick(groups,g=>g.Weight,random);
        int id=Pick(group.Options,o=>o.Weight,random).Value;
        if(id is <1 or >255)throw new InvalidDataException("Magic-seal option does not fit the native field");
        return new((byte)id,Quality(),Quality());
        byte Quality()
        {
            var band=Pick(definition.QualityBands,b=>b.Weight,random);
            if(!double.IsFinite(band.Minimum) || !double.IsFinite(band.Maximum) || band.Minimum<0 || band.Maximum>1 || band.Minimum>band.Maximum)
                throw new InvalidDataException("Magic-seal quality band is invalid");
            double ratio=band.Minimum+(band.Maximum-band.Minimum)*Draw(10001,random)/10000.0;
            return checked((byte)Math.Clamp((int)Math.Round(tier.MinimumQuality+(tier.MaximumQuality-tier.MinimumQuality)*ratio,
                MidpointRounding.AwayFromZero),tier.MinimumQuality,tier.MaximumQuality));
        }
    }
    private static T Pick<T>(IEnumerable<T> source,Func<T,int> weight,Func<int,int> random)
    {
        var rows=source.ToArray();if(rows.Any(r=>weight(r)<0))throw new InvalidDataException("Negative magic-seal weight");
        int total=checked(rows.Sum(weight));if(total<=0)throw new InvalidDataException("Magic-seal weighted pool is empty");
        int choice=Draw(total,random);
        foreach(var row in rows){choice-=weight(row);if(choice<0)return row;}
        throw new InvalidDataException("Magic-seal draw is outside its pool");
    }
    private static int Draw(int maximum,Func<int,int> random)
    {int value=random(maximum);return value>=0 && value<maximum?value:throw new InvalidDataException("Magic-seal random source is outside bounds");}
    private static void RequireSource(LocalItemAsset row)
    {
        if(row.Location!=0 || row.Template.Kind==LocalItemKind.Stackable || row.Count!=1 || row.InstanceId==Guid.Empty
            || row.Attributes.MagicSeal is not null || !LocalEquipmentCraftRules.Available(row) || !Supported(row))
            throw new InvalidDataException("Magic-seal removal requires an unlocked sealed equipment instance");
    }
    // 封印只占核心 0x47..0x56，与强化、增幅、锻造、附魔互不影响，先强化后解封和先解封后强化都成立。
    private static bool Supported(LocalItemAsset row)
    {
        var plain=row with {Attributes=row.Attributes with {MagicSeal=null}};
        return LocalItemRules.OrdinaryNew(plain)||LocalEquipmentCraftRules.UpgradeShape(plain);
    }
    public static void ValidateState(LocalItemAsset row)
    {
        if(row.Attributes.MagicSeal is not {} state)return;
        var options=state.Options.ToArray();
        if(state.First is null || state.Third is not null && state.Second is null || state.PolicyVersion!=1 || state.GoldCost==0
            || state.ResourceHash!=row.Template.ResourceHash || options.Any(o=>o.Id==0 || o.FirstRatio>100 || o.SecondRatio>100)
            || options.Select(o=>o.Id).Distinct().Count()!=options.Length || row.Template.Kind==LocalItemKind.Stackable
            || !Supported(row))
            throw new InvalidDataException("Saved magic-seal state is invalid or conflicts with opaque equipment fields");
        if(state.Modification is {} change&&(change.GoldCost==0||change.Index>=options.Length
            ||change.Option is not {Id:>0,FirstRatio:<=100,SecondRatio:<=100}
            ||options.Where((_,i)=>i!=change.Index).Any(o=>o.Id==change.Option.Id)))
            throw new InvalidDataException("Invalid saved magic-seal modification");
    }
    // One original bag UID, one typed unseal or single-option change, exact debit, no other mutation.
    public static Guid ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        ImmutableHashSet<Guid>? crafted=null)
    {
        var oldRows=LocalItemRules.All(before);var rows=LocalItemRules.All(next);
        if(oldRows.All(r=>r.Attributes.MagicSeal is null) && rows.All(r=>r.Attributes.MagicSeal is null))return Guid.Empty;
        var oldById=oldRows.ToDictionary(r=>r.InstanceId);
        var changed=rows.Where(r=>oldById.TryGetValue(r.InstanceId,out var old) && old.Attributes.MagicSeal!=r.Attributes.MagicSeal).ToArray();
        if(changed.Length==0)return Guid.Empty;
        if(changed.Length!=1)throw new InvalidDataException("Magic-seal mutation must target one instance");
        var row=changed[0];var old=oldRows.Single(o=>o.InstanceId==row.InstanceId);ValidateState(row);
        // 转圣物先由打造目录逐项重算与比对整笔交易。只允许这一件原地改版的装备移除旧魔封。
        if(row.Attributes.MagicSeal==null&&crafted is {Count:1}&&crafted.Contains(row.InstanceId)
            &&old.Template.TemplateId!=row.Template.TemplateId&&old.Location==0&&row.Location==0&&old.Slot==row.Slot
            &&next.Receipts.TryGetValue(LocalEquipmentCraftRules.Key(before),out var receipt)
            &&System.Text.Json.JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Input) is
                {Command.Method:LocalEquipmentCraftMethod.Convert,InstanceId:var converted}&&converted==row.InstanceId)
            return Guid.Empty;
        var state=row.Attributes.MagicSeal??throw new InvalidDataException("Magic-seal state cannot be removed");
        uint cost=state.GoldCost;
        if(old.Attributes.MagicSeal is {} original)
        {
            ValidateState(old);
            if(old.Location!=0||!LocalEquipmentCraftRules.Available(old)||old.Slot>LocalItemRules.BagLastSlot(old,before)
                ||state.Modification is not {} change||original with {Modification=change}!=state
                ||original.Modification is {} previous&&previous.Index!=change.Index)
                throw new InvalidDataException("Magic-seal modification changed the original seal or selected index");
            cost=change.GoldCost;
        }
        else
        {
            RequireSource(old);
            if(state.Modification is not null)throw new InvalidDataException("First unseal cannot include a modification");
        }
        var restored=LocalItemRules.WithItems(next,rows.Select(r=>r.InstanceId==old.InstanceId?r with {Attributes=old.Attributes}:r)) with {Gold=before.Gold};
        if((row.Attributes with {MagicSeal=old.Attributes.MagicSeal})!=old.Attributes || !LocalItemRules.Same(old,row with {Attributes=old.Attributes})
            || before.Gold<cost || next.Gold!=before.Gold-cost
            || !LocalItemRules.SameAssets(before,restored) || character!=account.Selected)
            throw new InvalidDataException("Magic-seal mutation changed unrelated assets, character facts or payment");
        return old.InstanceId;
    }
}
