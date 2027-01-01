using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAvatarBoxChoice(uint TemplateId,byte Ability);
public sealed record LocalAvatarBoxCommand(ushort Seq,ushort Slot,byte Category,byte Color,
    ImmutableArray<LocalAvatarBoxChoice> Choices) : LocalCommerceCommand(Seq);
public sealed record LocalAvatarBoxProduct(LocalSpecialTemplate Template,ImmutableDictionary<byte,ushort> Abilities)
{
    public uint Model {get;init;}
    public long ResourcePeriod {get;init;}
    public byte AttachType {get;init;}
}
public sealed record LocalAvatarBoxCategory(byte Index,byte Color,ImmutableArray<LocalAvatarBoxProduct> Products);
public sealed record LocalAvatarBoxDefinition(LocalItemTemplate Source,ImmutableArray<LocalAvatarBoxCategory> Categories)
{
    public int SelectionCount {get;init;}
}

public static class LocalAvatarBoxRules
{
    public const uint AutumnBox=490709620;
    public static LocalCharacter Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarBoxCommand command,
        LocalAvatarBoxDefinition definition,DateTimeOffset now,out LocalAssetsSnapshot assets)
    {
        var character=account.Selected??throw new LocalEntryLeaseException();
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==command.Slot)
            ??throw new InvalidDataException("Avatar box source slot is empty");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)
            || source.Attributes.Locked || !LocalItemRules.OrdinaryNew(source) || source.Count==0
            || source.Attributes.ExpiresAt is {} expiry && expiry<=now.ToUnixTimeSeconds()
            || source.Template.ResourceExpiration is {} end && end<=now.ToUnixTimeSeconds()
            || character.Level<source.Template.MinimumLevel || character.Job>=16 || (source.Template.UsableJobs&(1<<character.Job))==0
            || !LocalItemQuickSlots.OpenInventory(source,before))
            throw new InvalidDataException("Avatar box source, expiry or character is unavailable");
        if(command.Choices.IsDefaultOrEmpty || command.Choices.Length>255 || command.Choices.Any(c=>c is null)
            || command.Choices.Select(c=>c.TemplateId).Distinct().Count()!=command.Choices.Length || definition.SelectionCount is <0 or >255)
            throw new InvalidDataException("Avatar box requires distinct complete selections");
        var category=definition.Categories.SingleOrDefault(c=>c.Index==command.Category && c.Color==command.Color)
            ??throw new InvalidDataException("Avatar box category is unavailable");
        if(category.Products.IsDefaultOrEmpty || command.Choices.Length!=(definition.SelectionCount==0?category.Products.Length:definition.SelectionCount)
            || definition.SelectionCount==0 && !category.Products.Select(p=>p.Template.TemplateId).SequenceEqual(command.Choices.Select(c=>c.TemplateId)))
            throw new InvalidDataException("Avatar box choices differ from the complete PVF category");
        var grants=command.Choices.Select(choice=>
        {
            var product=category.Products.SingleOrDefault(p=>p.Template.TemplateId==choice.TemplateId)
                ??throw new InvalidDataException("Avatar box choice is absent from its category");
            // FF 是客户端对不展示属性选择的盒子的“默认属性”哨兵；取该头像模板的最小合法属性。
            byte ability=choice.Ability==byte.MaxValue
                ?product.Abilities.Where(row=>(row.Value&product.Template.UsableJobs)!=0).Select(row=>row.Key)
                    .DefaultIfEmpty((byte)0).Min()
                :LocalGiftSpecialRewards.SelectedAbility(product.Abilities,choice.Ability);
            // The box permits choosing another job's set. The option must belong to that set's template.
            if(!product.Abilities.TryGetValue(ability,out ushort jobs) || (jobs&product.Template.UsableJobs)==0)
                throw new InvalidDataException("Avatar box selected ability is unavailable");
            return LocalGiftSpecialRewards.Avatar(product,ability,now);
        }).ToImmutableArray();
        var next=character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,grants)};
        assets=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        return next;
    }
}
