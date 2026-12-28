using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static partial class LocalEpicProduction
{
    // etc/epicproduction/epicproduction.etc [need item type change] and its
    // special alternative. C1410 names slots and templates without quantities.
    private static ImmutableArray<LocalEpicInput> ReplacementCost(ImmutableArray<LocalEpicInput> rows)
    {
        if(rows is [{Template:10163199,Count:1}])return rows;
        if(rows.Length!=2||rows.Any(r=>r.Count!=1)||!rows.Any(r=>r.Template==10158124)||!rows.Any(r=>r.Template==10163135))
            throw new InvalidDataException("Replacement requires the ticket or both payment slots");
        return [..rows.Select(r=>r with {Count=r.Template==10158124?30u:100u})];
    }

    // etc/customability/epicproductionability.etc: groups 1/2 map to native
    // option positions 0/1. Only production weapons have this pair of slots.
    private static bool ValidChoice(int group,byte choice)=>group switch
    {
        0=>choice is >=1 and <=4,
        1=>choice is >=11 and <=22,
        _=>false
    };

    private sealed record OptionInput(Guid OwnerGuid,long Epoch,LocalEpicProductionCommand command);

    private static (LocalAssetsSnapshot Assets,Guid Weapon) PlanOption(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalEpicProductionCommand command,DateTimeOffset now)
    {
        if(command is not {Opcode:1413,Target:0,Inputs.IsEmpty:true,Option:{} option}
            ||account.Selected is not {Level:>=55,Gameplay.Initialized:true})
            throw new InvalidDataException("Invalid production ability operation");
        var bag=LocalItemRules.All(assets).Where(i=>i.Location==0).OrderBy(i=>i.Slot).ToArray();
        if(!ValidChoice(option.Group,option.Choice)||option.Slot is <9 or >64
            ||bag.SingleOrDefault(i=>i.Slot==option.Slot) is not {Template.Kind:LocalItemKind.Weapon,Count:1} weapon
            ||!LocalItemQuickSlots.OpenInventory(weapon,assets)||!Choices.Any(job=>job.Contains((int)weapon.Template.TemplateId))
            ||weapon.Attributes is not {Locked:false,ExpiresAt:null,Amalgamation:0,FusionSource:null,Mythology:null})
            throw new InvalidDataException("Invalid production weapon, ability group or choice");
        var slots=weapon.Raw119.AsSpan(114,5);
        if(slots[option.Group]==option.Choice||slots[0]!=0&&!ValidChoice(0,slots[0])
            ||slots[1]!=0&&!ValidChoice(1,slots[1])||slots[2..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Unchanged or incompatible production weapon abilities");
        uint stone=option.Choice switch
        {
            1 or >=11 and <=13=>3168,
            2 or >=14 and <=16=>3169,
            3 or >=17 and <=19=>3172,
            _=>3173
        };
        uint amount=option.Group==0?50u:100u;
        LocalAssetDebit Spend(uint id,uint count)
        {
            var row=bag.FirstOrDefault(i=>i.Template.TemplateId==id&&i.Count>=count&&!i.Attributes.Locked
                &&(LocalItemQuickSlots.OpenInventory(i,assets)||LocalSharedMaterialRules.IsShared(i))
                &&(i.Attributes.ExpiresAt is not {} end||end>now.ToUnixTimeSeconds()))
                ??throw new InvalidDataException("Insufficient production ability materials");
            return new(row.InstanceId,count,row);
        }
        // Option edits have a separate ledger so they cannot initialize or overwrite the queue.
        string input=JsonSerializer.Serialize(new OptionInput(account.OwnerGuid,account.Epoch,command));
        var receipt=new LocalRewardReceipt(OptionPrefix+checked(assets.Revision+1),input,weapon.InstanceId.ToString("N"));
        var next=LocalAssetMutations.PlanChange(account,assets,
            [Spend(stone,amount),Spend(10163135,amount),Spend(10099774,option.Group==0?20u:50u)],[],new(),receipt);
        var changed=weapon with {Raw119=weapon.Raw119.SetItem(114+option.Group,option.Choice)};
        return (LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(i=>i.InstanceId==weapon.InstanceId?changed:i)),weapon.InstanceId);
    }

    internal static Guid ValidateOption(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,ImmutableArray<string> additions)
    {
        if(!additions.Any(k=>k.StartsWith(OptionPrefix,StringComparison.Ordinal)))return Guid.Empty;
        if(additions.Length!=1||account.Selected!=character)throw new InvalidDataException("Production ability requires a standalone change");
        OptionInput request;
        try{request=JsonSerializer.Deserialize<OptionInput>(next.Receipts[additions[0]].Input)??throw new JsonException();}
        catch(JsonException ex){throw new InvalidDataException("Malformed production ability receipt",ex);}
        var plan=PlanOption(account,before,request.command,DateTimeOffset.UtcNow);
        if(!LocalItemRules.SameAssets(plan.Assets,next))
            throw new InvalidDataException("Production ability or cost differs from the original weapon and materials");
        return plan.Weapon;
    }
}
