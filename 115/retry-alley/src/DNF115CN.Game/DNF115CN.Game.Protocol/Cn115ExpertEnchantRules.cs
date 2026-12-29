using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
namespace DNF115CN.Game.Protocol;

/// <summary>Current EXJ recipe and card restrictions. Settlement probability and progression use explicit server policy.</summary>
public sealed class Cn115ExpertEnchantRules(PvfExpertEnchantmentRecipes recipes, PvfContentStore content)
{
    public sealed record Plan(InventoryItemRecord Equipment, InventoryItemRecord Card, byte[] Replacement,
        IReadOnlyList<EquipmentMaterialConsumption> Materials, IReadOnlyList<EquipmentSharedConsumption> Shared);
    public Plan Quote(Cn115ExpertEnchantWire.Request request,int machineLevel,IReadOnlyList<InventoryItemRecord> items)
    {
        if(request.Kind!=2 || request.SourceSpace!=0 || request.TargetSpace!=0
            || request.SourceSlot<9 || request.TargetSlot<9 || request.SourceSlot>short.MaxValue
            || request.TargetSlot>short.MaxValue || request.SourceSlot==request.TargetSlot)
            throw new InvalidDataException("Unsupported enchant service coordinates");
        InventoryItemRecord Require(ushort slot)=>items.SingleOrDefault(x=>x.Address==new ItemAddress(0,(short)slot))
            ??throw new InvalidDataException("Enchant service item missing");
        var equipment=Require(request.SourceSlot);var card=Require(request.TargetSlot);
        if(equipment.State.Length!=212 || card.State.Length!=212 || equipment.State[10]!=0
            || equipment.Fusion is {Length:>0} || equipment.Sockets.Length!=0 || equipment.Auxiliary.Length!=0
            || card.Sockets.Length!=0 || card.Auxiliary.Length!=0 || card.Fusion is {Length:>0})
            throw new InvalidDataException("Enchant service requires ordinary equipment and card");
        var entry=recipes.Find(card.Item)??throw new InvalidDataException("Card not in current EXJ rarity recipes");
        if(entry.RecipeItem!=request.RecipeItem || entry.RequiredLevel>machineLevel)
            throw new InvalidDataException("Enchant recipe or required machine level mismatch");
        var definition=content.FindStackable(entry.RecipeItem)??throw new InvalidDataException("Missing recipe item");
        if(PvfStackableInventoryRules.Read(definition).Type!="[recipe]"
            || !PvfEnchantmentRules.Values(definition.Sections,"[string data]").Any(x=>x.GetString()=="[enchant]"))
            throw new InvalidDataException("Wrong recipe domain");
        var parsed=PvfEnchantmentRules.ReadCard(content.FindStackable(card.Item)??throw new InvalidDataException("Missing monster card"));
        var bead=content.FindStackable(entry.ResultItem)??throw new InvalidDataException("Missing card result definition");
        var target=content.FindEquipment(equipment.Item)??throw new InvalidDataException("Source is not equipment");
        if(!PvfEnchantmentRules.Allows(bead,parsed,target))throw new InvalidDataException("Card equipment restriction");
        byte tier=card.State[18];if(!parsed.Tiers.Any(t=>t.Index==tier))throw new InvalidDataException("Unsupported card tier");
        var needs=new Dictionary<uint,uint>{{card.Item,1}};
        var values=PvfEnchantmentRules.Values(definition.Sections,"[input item]");
        if(values.Length==0 || values.Length%2!=0 || values.Length>128)throw new InvalidDataException("Malformed recipe input");
        for(int i=0;i<values.Length;i+=2){uint id=values[i].GetUInt32(),count=values[i+1].GetUInt32();
            if(id==0||count==0||id==equipment.Item||id==card.Item)throw new InvalidDataException("Ambiguous recipe input");
            needs[id]=checked(needs.GetValueOrDefault(id)+count);}
        var materials=new List<EquipmentMaterialConsumption>();var shared=new List<EquipmentSharedConsumption>();
        foreach(var need in needs){uint left=need.Value;
            foreach(var row in items.Where(x=>x.Item==need.Key && x.Instance!=equipment.Instance
                && (x.Item!=card.Item || x.Instance==card.Instance)).OrderBy(x=>x.Address.Space).ThenBy(x=>x.Address.Slot)){
                if(row.State.Length!=212||row.Sockets.Length!=0||row.Auxiliary.Length!=0||row.Fusion is {Length:>0})continue;
                uint count=BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6));uint take=Math.Min(left,count);if(take==0)continue;
                if(SqliteAccountMaterialStore.Contains(row.Item))shared.Add(new(row.Item,count,take));
                else if(row.Address.Space==0&&row.Address.Slot>=9)materials.Add(new(row,take));else continue;
                left-=take;if(left==0)break;
            }
            if(left!=0)throw new InvalidDataException("Missing enchant card or recipe material");
        }
        var state=EquipmentEnhancementCn115.Read(equipment.State) with {Card=card.Item,CardLevel=tier};
        return new(equipment,card,EquipmentEnhancementCn115.Apply(equipment.State,state),materials,shared);
    }
}
