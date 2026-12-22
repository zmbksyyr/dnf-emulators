using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalLostLandShop
{
    // CN100 Joann and the island merchants. Level ranges belong to use,
    // not to payment: buying a higher tier neither equips nor activates it.
    private sealed record Offer(uint Shop,uint Cost,uint Price,bool Gear=false,uint Other=0,int Min=1,int Max=int.MaxValue);
    private sealed record Drawing(uint Equipment,uint FirstFragment);
    private static readonly ImmutableDictionary<uint,Drawing> Drawings=new Dictionary<uint,Drawing>
    {
        // Diagram order: necklace, ring, bracelet; fragment order: necklace, bracelet, ring.
        [10092904]=new(100300097,10092857),[10092905]=new(100321882,10092863),[10092906]=new(100312032,10092860),
        [10092907]=new(100300098,10092866),[10092908]=new(100321883,10092872),[10092909]=new(100312033,10092869),
        [10092910]=new(100300099,10092875),[10092911]=new(100321884,10092881),[10092912]=new(100312034,10092878)
    }.ToImmutableDictionary();
    private static readonly ImmutableDictionary<uint,Offer> Offers=BuildOffers();
    public static IEnumerable<uint> TemplateIds=>Offers.Keys.Concat(Offers.Values.Select(o=>o.Cost))
        .Concat(Drawings.Values.Select(d=>d.Equipment)).Concat(Enumerable.Range(10092857,27).Select(id=>(uint)id)).Distinct();

    private static ImmutableDictionary<uint,Offer> BuildOffers()
    {
        var table=new Dictionary<uint,Offer>
        {
            [10003660]=new(71,10001802,3),
            [100351958]=new(71,10092849,1500,true,Min:65),[100351959]=new(71,10092849,1500,true,Min:65),
            [100351960]=new(71,10092849,1500,true,Min:65),[100351961]=new(71,10092849,1500,true,Min:65),
            [100351979]=new(71,10092849,3000,true,Min:75),
            [100342922]=new(71,10092849,2000,true,Min:60),[100342923]=new(71,10092849,2000,true,Min:60),
            [100342924]=new(71,10092849,2000,true,Min:75),[100342925]=new(71,10092849,2000,true,Min:75),
            [100342943]=new(71,10092849,4000,true,Min:75),
            [10092764]=new(1005,10092845,10),[10092741]=new(1006,10092845,10),
            [10092956]=new(1007,10092844,10),[10092955]=new(1007,10092845,10),
            [10092958]=new(1007,10092846,10),[10092957]=new(1007,10092847,10),
            [10093341]=new(1007,10092849,5)
        };
        foreach(uint id in Drawings.Keys)table.Add(id,new(71,10092849,100));
        for(int tier=0;tier<5;tier++)
        {
            uint index=(uint)tier,crystal=10092844+index;
            table.Add(10093701+index,new(71,crystal,50,Max:tier==4?86:40+10*tier));
            table.Add(10093342+index,new(101,10092849,10));
            table.Add(crystal+1,new(1007,crystal,3));
            // Three HP and three MP series, five tiers per series.
            for(uint series=0;series<6;series++)
                table.Add(10092913+series*5+index,new(1005,crystal,10*(1+series%3),Other:1006,
                    Min:25+tier*10,Max:tier==4?85:34+tier*10));
        }
        for(int tier=0;tier<6;tier++)
        {
            uint index=(uint)tier,price=tier==5?20u:100u;
            table.Add(10092885+index,new(101,10092844+index,price,Min:25+10*tier,Max:34+10*tier));
            table.Add(10092891+index,new(101,10092844+index,price*3,Min:25+10*tier,Max:34+10*tier));
        }
        return table.ToImmutableDictionary();
    }

    // Own the shop even on an invalid NPC. Do not fall back to a generic
    // town purchase when a dungeon NPC or its material price is incorrect.
    public static bool Handles(uint shop,uint npc)=>shop is 71 or 101 or 1005 or 1006 or 1007;
    public static bool WithinLevel(uint item,int level)=>!Offers.TryGetValue(item,out var offer)
        ||level>=offer.Min&&level<=offer.Max;
    public static bool IsDrawing(uint id)=>Drawings.ContainsKey(id);

    private static void RequireScene(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalLostLandRun? run)
    {
        LocalAssetsRules.Validate(assets,account);
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {Level:>0}
            ||run is not null&&(!run.Current(account)||!run.Loaded||run.Time.Expired||account.Selected.Gameplay.Progression.Hp==0))
            throw new InvalidDataException("Lost Land exchange requires a ready town or a live island visit");
    }
    private static bool AtShop(LocalCharacter character,LocalLostLandRun? run,uint shop,uint npc)=>run?.Room.MapId switch
    {
        null=>character is {Town:40,Area:0}&&(shop,npc) is (71,146) or (101,1055),
        LocalLostLandRun.Start=>shop==71&&npc is 1053 or 146,
        38039=>(shop,npc) is (1005,1051) or (1006,1054),
        LocalLostLandRun.Doctor=>shop==1007&&npc==1052,
        _=>false
    };

    private static LocalItemTemplate Product(Func<uint,LocalItemTemplate?> template,uint id,bool gear)
    {
        if(template(id) is not {} product||product.TemplateId!=id||!LocalItemRules.ValidTemplate(product)
            ||product.Kind!=(gear?LocalItemKind.Equipment:LocalItemKind.Stackable)||product.AccountCommonInventory
            ||product.PetConsumable||product.FateCollection)
            throw new InvalidDataException("Lost Land product has no matching ordinary inventory template");
        return product;
    }

    // The client supplies a product and quantity, never the price or chosen payment rows.
    private static void Pay(ImmutableArray<LocalAssetDebit>.Builder debits,LocalAssetsSnapshot assets,
        uint material,uint amount,DateTimeOffset now,ushort? selectedSlot=null)
    {
        foreach(var row in assets.Items.Where(i=>i.Template.TemplateId==material).OrderBy(i=>i.Slot))
        {
            if(selectedSlot is {} slot&&row.Slot!=slot||row.Template.Kind!=LocalItemKind.Stackable
                ||!LocalItemQuickSlots.OpenInventory(row,assets)||!LocalItemRules.OrdinaryNew(row)
                ||row.Attributes.ExpiresAt is {} expiry&&expiry<=now.ToUnixTimeSeconds())continue;
            uint take=Math.Min(row.Count,amount);
            debits.Add(new(row.InstanceId,take,row));amount-=take;
            if(amount==0)return;
        }
        throw new InvalidDataException("Lost Land requires sufficient unlocked materials in the selected character's bag");
    }

    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalLostLandRun? run,
        LocalNpcBuyCommand command,Func<uint,LocalItemTemplate?> template)
    {
        RequireScene(account,assets,run);
        if(command.Kind!=0||command.Count is 0 or >ushort.MaxValue||!AtShop(account.Selected!,run,command.Shop,command.Npc)
            ||!Offers.TryGetValue(command.Template,out var offer)||command.Shop!=offer.Shop&&command.Shop!=offer.Other)
            throw new InvalidDataException("Lost Land product is not offered by this merchant");
        var product=Product(template,command.Template,offer.Gear);
        if(command.Count>LocalItemRules.StackCapacity(product)||offer.Gear&&command.Count!=1)
            throw new InvalidDataException("Lost Land purchase exceeds a single product stack");
        var now=DateTimeOffset.UtcNow;var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        Pay(debits,assets,offer.Cost,checked(command.Count*offer.Price),now);
        return LocalAssetMutations.PlanChange(account,assets,debits.ToImmutable(),[LocalGiftBoxRules.Grant(product,command.Count,now)],new());
    }

    public static LocalAssetsSnapshot PlanAssembly(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalLostLandRun? run,
        ushort slot,Func<uint,LocalItemTemplate?> template)
    {
        RequireScene(account,assets,run);
        if(slot is <3 or >120||assets.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==slot) is not {} drawing
            ||!Drawings.TryGetValue(drawing.Template.TemplateId,out var recipe))
            throw new InvalidDataException("Lost Land assembly requires the selected drawing");
        var product=Product(template,recipe.Equipment,true);
        var now=DateTimeOffset.UtcNow;var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        Pay(debits,assets,drawing.Template.TemplateId,1,now,slot);
        for(uint part=0;part<3;part++)Pay(debits,assets,recipe.FirstFragment+part,1,now);
        return LocalAssetMutations.PlanChange(account,assets,debits.ToImmutable(),[LocalGiftBoxRules.Grant(product,1,now)],new());
    }

    // ACK25 first removes the diagram and then the three fragments. Use
    // committed UID deltas, not a second inventory search for payment.
    public static ushort[] AssemblySlots(LocalAssetsSnapshot before,LocalAssetsSnapshot after,ushort drawingSlot)
    {
        var remaining=after.Items.ToDictionary(i=>i.InstanceId,i=>i.Count);
        var spent=before.Items.Where(i=>i.Location==0&&i.Count>remaining.GetValueOrDefault(i.InstanceId))
            .OrderByDescending(i=>i.Slot==drawingSlot).ThenBy(i=>i.Template.TemplateId).ToArray();
        if(spent.Length!=4||spent[0].Slot!=drawingSlot||!Drawings.TryGetValue(spent[0].Template.TemplateId,out var drawing)
            ||spent.Any(i=>i.Count-remaining.GetValueOrDefault(i.InstanceId)!=1)
            ||spent.Skip(1).Where((i,n)=>i.Template.TemplateId!=drawing.FirstFragment+n).Any())
            throw new InvalidDataException("Lost Land assembly has no matching four-slot consumption");
        return spent.Select(i=>i.Slot).ToArray();
    }
}
