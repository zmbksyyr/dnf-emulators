using System.Collections.Immutable;

namespace Serve100.Game;

// A batch is one transaction. Replay the same catalog rolls on both sides of the
// SQLite lock; neither returned material counts nor a missing item prove a disassembly.
public sealed record LocalEpicPieceRecipe(uint Piece,uint Count,uint Legendary,uint Epic);
public sealed record LocalEquipmentDisassemblyPlan(LocalDisassembleCommand Request,int Seed,
    LocalAssetsSnapshot Assets,ILocalCommerceCatalog Catalog,ILocalItemTemplates Templates)
{
    public ImmutableDictionary<uint,uint> EpicPieces {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    public int BladeCount {get;init;}
    /// <summary>本批分解的宠物装备，只有内辅会带。</summary>
    public ImmutableArray<Guid> Artifacts {get;init;}=[];
}

public static class LocalEquipmentDisassemblyRules
{
    public static LocalEquipmentDisassemblyPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalDisassembleCommand request,ILocalCommerceCatalog catalog,ILocalItemTemplates templates,int seed)
    {
        if(!before.Current(account)||account.Selected is not {} character)throw new LocalEntryLeaseException();
        if(request.Shortcut==Guid.Empty)catalog.RequireDisassembly(character,request.Npc);
        bool artifacts=request.List==LocalPetArtifactTrade.List&&request.Shortcut!=Guid.Empty;
        if(!artifacts&&request.List!=0||request.Tool!=ushort.MaxValue||request.Slots.IsDefault||request.Slots.Length is <1 or >56
            ||request.Slots.Distinct().Count()!=request.Slots.Length)
            throw new InvalidDataException("Unsupported NPC disassembly list/tool/source");
        var consumes=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var rewards=new Dictionary<uint,uint>();var random=new Random(seed);
        var fragments=ImmutableDictionary.CreateBuilder<uint,uint>();
        var items=LocalItemRules.All(before);
        var removed=ImmutableArray.CreateBuilder<Guid>();
        int bladeCount=0;
        void Reward(uint template)
        {
            foreach(var reward in catalog.DisassemblyRewards(template,random))
                rewards[reward.Key]=checked(rewards.GetValueOrDefault(reward.Key)+reward.Value);
        }
        foreach(ushort slot in request.Slots)
        {
            if(artifacts)
            {
                var artifact=LocalPetArtifactTrade.Require(character,slot);
                removed.Add(artifact.InstanceId);Reward(artifact.Template.TemplateId);
                continue;
            }
            var row=items.SingleOrDefault(a=>a.Location==0&&a.Slot==slot)??throw new InvalidDataException("Disassembly source is absent");
            if(row.Attributes.DisjointRestricted||row.Attributes.Locked)throw new InvalidDataException("Acquired equipment forbids disassembly");
            if(row.Attributes.Amalgamation!=0)throw new InvalidDataException("Fused equipment cannot be disassembled");
            // 强化、增幅、锻造过的装备一样可以分解，附加的数值随装备一起消失。
            if(slot is <9 or >64||row.Count!=1||row.Template.Kind==LocalItemKind.Stackable)
                throw new InvalidDataException("Disassembly requires equipment from the bag");
            consumes.Add(new(row.InstanceId,1,row));
            if(LocalBladeEquipment.Contains(row.Template.TemplateId)&&LocalBladeStory.IsBlade(character)&&LocalFestivalCalendar.Active(368))
            {
                bladeCount++;
                rewards[LocalBladeEquipment.Badge]=rewards.GetValueOrDefault(LocalBladeEquipment.Badge)+1;
                continue;
            }
            Reward(row.Template.TemplateId);
            if(catalog.DisassemblyPieces(row.Template.TemplateId,random) is {} pieces)
                fragments[pieces.Piece]=checked(fragments.GetValueOrDefault(pieces.Piece)+pieces.Count);
        }
        if(rewards.Count==0)throw new InvalidDataException("Disassembly reward pool is empty");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var (id,count) in rewards)
        {
            if(templates.Get(id) is not {Kind:LocalItemKind.Stackable} t||t.TemplateId!=id)
                throw new InvalidDataException("Disassembly reward pool is invalid");
            grants.Add(id==LocalBladeEquipment.Badge?LocalGiftBoxRules.Grant(t,count,DateTimeOffset.UtcNow):
                new(t,count,new(0,t.MaximumDurability)));
        }
        var assets=LocalAssetMutations.PlanChange(account,before,consumes.ToImmutable(),grants.ToImmutable(),new());
        return new(request,seed,assets,catalog,templates){EpicPieces=fragments.ToImmutable(),Artifacts=removed.ToImmutable(),BladeCount=bladeCount};
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentDisassemblyPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Templates,plan.Seed);
        if(expected.BladeCount!=plan.BladeCount||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!expected.Artifacts.SequenceEqual(plan.Artifacts)||expected.EpicPieces.Count!=plan.EpicPieces.Count
            ||expected.EpicPieces.Any(p=>plan.EpicPieces.GetValueOrDefault(p.Key)!=p.Value))
            throw new InvalidDataException("Equipment disassembly changed the batch or its frozen rewards");
    }
}
