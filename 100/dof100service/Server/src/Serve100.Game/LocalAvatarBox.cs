using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalAvatarBoxChoice(uint TemplateId,byte Ability);
public sealed record LocalAvatarBoxCommand(ushort Seq,ushort Slot,byte Category,byte Color,
    ImmutableArray<LocalAvatarBoxChoice> Choices) : LocalCommerceCommand(Seq);
public sealed record LocalAvatarBoxProduct(LocalSpecialTemplate Template,ImmutableDictionary<byte,ushort> Abilities);
public sealed record LocalAvatarBoxCategory(byte Index,byte Color,ImmutableArray<LocalAvatarBoxProduct> Products);
public sealed record LocalAvatarBoxDefinition(LocalItemTemplate Source,ImmutableArray<LocalAvatarBoxCategory> Categories);

public static class LocalAvatarBoxRules
{
    public const uint AutumnBox=490709620;
    public static LocalCharacter Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarBoxCommand command,
        LocalAvatarBoxDefinition definition,DateTimeOffset now,out LocalAssetsSnapshot assets)
    {
        var character=account.Selected??throw new LocalEntryLeaseException();
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==command.Slot)
            ??throw new InvalidDataException("Avatar box source slot is empty");
        if(source.Template!=definition.Source || source.Template.TemplateId!=AutumnBox || !source.Template.CashPackageReward
            || source.Attributes.Locked || !LocalItemRules.OrdinaryNew(source) || source.Count==0
            || source.Attributes.ExpiresAt is {} expiry && expiry<=now.ToUnixTimeSeconds()
            || source.Template.ResourceExpiration is {} end && end<=now.ToUnixTimeSeconds()
            || character.Level<source.Template.MinimumLevel || character.Job>=16 || (source.Template.UsableJobs&(1<<character.Job))==0
            || command.Slot<source.Template.FirstBagSlot || command.Slot>LocalItemRules.BagLastSlot(source,before))
            throw new InvalidDataException("Avatar box source, expiry or character is unavailable");
        if(command.Choices.IsDefault || command.Choices.Length!=9 || command.Choices.Any(c=>c is null)
            || command.Choices.Select(c=>c.TemplateId).Distinct().Count()!=9)
            throw new InvalidDataException("Avatar box requires nine distinct selections");
        var category=definition.Categories.SingleOrDefault(c=>c.Index==command.Category && c.Color==command.Color)
            ??throw new InvalidDataException("Avatar box category is unavailable");
        if(category.Products.Length!=9 || !category.Products.Select(p=>p.Template.TemplateId).SequenceEqual(command.Choices.Select(c=>c.TemplateId)))
            throw new InvalidDataException("Avatar box choices differ from the complete PVF category");
        var grants=category.Products.Select((product,i)=>
        {
            byte ability=command.Choices[i].Ability;
            // The box permits choosing another job's set. The option must belong to that set's template.
            if(!product.Abilities.TryGetValue(ability,out ushort jobs) || (jobs&product.Template.UsableJobs)==0 || ability==255)
                throw new InvalidDataException("Avatar box selected ability is unavailable");
            uint seed=(uint)RandomNumberGenerator.GetInt32(1,999999999);var core=new byte[153];
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),product.Template.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),seed);
            BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),ability);
            return new LocalSpecialAssetGrant(product.Template,new(seed,ability),core.ToImmutableArray(),
                new(Guid.Empty,LocalSpecialAssetsRules.InitialAvatarSockets(product.Template),[],0));
        }).ToImmutableArray();
        var next=character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,grants)};
        assets=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        return next;
    }
}
