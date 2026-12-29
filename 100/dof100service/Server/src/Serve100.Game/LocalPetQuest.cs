using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPetQuestDefinition(int Kind,byte Level,int Next,ImmutableArray<uint> Sources,
    LocalSpecialTemplate? Output,uint MinimumExp)
{
    public byte MinimumOutputLevel {get;init;}
}
public sealed record LocalPetQuestPlan(ushort Quest,ILocalQuestCatalog Catalog,LocalCharacter Character,LocalAssetsSnapshot Assets);

public static class LocalPetQuestRules
{
    private static LocalSpecialAsset? Equipped(LocalGameplayProfile profile)=>
        profile.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==26);
    private static string Owner(LocalSpecialAsset pet)=>FormattableString.Invariant($"pet-owner:{pet.InstanceId:N}:{pet.Pet!.NativeSerial}");
    public static bool Eligible(LocalCharacter c,LocalQuestDefinition q)
    {
        if(q.PetQuest is not {} step||Equipped(c.Gameplay) is not {Pet:{NativeSerial:>0} detail} pet
            ||!step.Sources.Contains(pet.Template.TemplateId)||detail.Level<step.Level
            ||pet.Attributes.Locked||pet.Attributes.ExpiresAt is {} end&&end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())return false;
        return !c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active)||active.Receipts.Contains(Owner(pet));
    }
    internal static LocalActiveQuest Bind(LocalCharacter c,LocalQuestDefinition q,LocalActiveQuest active)
    {
        if(!Eligible(c,q))throw new InvalidDataException("Cannot bind quest to the equipped pet");
        return active with {Receipts=active.Receipts.Add(Owner(Equipped(c.Gameplay)!))};
    }
    public static string CompletionKey(LocalGameplayProfile profile,LocalQuestDefinition q)
    {
        var pet=Equipped(profile)??throw new InvalidDataException("Pet quest requires an equipped pet");
        return FormattableString.Invariant($"quest-pet:{q.Id}:{pet.InstanceId:N}:{pet.Pet!.NativeSerial}");
    }
    internal static bool AlreadyEvolved(LocalCharacter c,LocalQuestDefinition q)=>
        !c.Gameplay.Quests.Active.ContainsKey(q.Id)&&Equipped(c.Gameplay)?.Template==q.PetQuest!.Output;
    // The reward changes the form of the equipped instance. It does not create a second pet.
    internal static LocalCharacter Evolve(LocalCharacter c,LocalQuestDefinition q)
    {
        if(q.PetQuest is not {Output:{} output} step||!Eligible(c,q)||!c.Gameplay.Quests.Active.ContainsKey(q.Id))
            throw new InvalidDataException("Pet quest needs its bound source form");
        var pet=Equipped(c.Gameplay)!;
        var detail=pet.Pet!;
        byte[] core=pet.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),output.TemplateId);
        var next=pet with {Template=output,Core153=core.ToImmutableArray(),Pet=detail with
            {Level=Math.Max(detail.Level,step.MinimumOutputLevel),Exp=Math.Max(detail.Exp,step.MinimumExp)}};
        var state=c.Gameplay.SpecialAssets;
        state=state with {Items=state.Items.Replace(pet,next)};
        LocalSpecialAssetsRules.Validate(state);
        return c with {Gameplay=c.Gameplay with {SpecialAssets=state}};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetQuestPlan plan)
    {
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} c}||!before.Current(account)
            ||plan.Catalog.Get(plan.Quest) is not {PetQuest.Output:not null} q
            ||!LocalQuestsRules.IsCurrentDungeonCandidate(c,q,plan.Catalog)||c.Gameplay.Quests.Active[q.Id].GmReady
            ||LocalQuestsRules.Remaining(c,before,q,plan.Catalog)!=0)
            throw new InvalidDataException("Pet quest is not ready for this owner");
        var key=CompletionKey(c.Gameplay,q);
        if(before.Receipts.ContainsKey(key)||!plan.Assets.Receipts.TryGetValue(key,out var receipt)
            ||plan.Character.Gameplay.Quests.Active.ContainsKey(q.Id)||plan.Character.Gameplay.Quests.Cleared.ContainsKey(q.Id)
            ||!LocalSpecialAssetsRules.SameState(Evolve(c,q).Gameplay.SpecialAssets,plan.Character.Gameplay.SpecialAssets))
            throw new InvalidDataException("Pet evolution differs from the bound quest or output form");
        var expected=LocalAssetsRules.PlanChange(account,before,LocalQuestsRules.Materials(before,q),[],new(),receipt,plan.Character);
        if(!LocalItemRules.SameAssets(expected,plan.Assets))throw new InvalidDataException("Pet evolution cost changed");
    }
}
