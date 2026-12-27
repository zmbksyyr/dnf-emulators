#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? UpgradeExpeditionGear(CharRow row,int from,long essence,int to,out string reason)
    {
        lock(_gate)
        {
            reason="请先把精髓和要升级的装备放入普通背包";
            if(!AeternaCN.Essence(essence) || from==to || to is <9 or >64 ||
                !AllowedBagPosition(row,essence,from)) return null;
            reason="请检查精髓的数量、格子和道具锁";
            var root=PrepareBagRemoval(row,[(0u,from,essence,1L)],out var bag);
            if(root==null) return null;
            var target=bag.FirstOrDefault(i=>i.Slot==to);
            reason="请检查目标装备的位置和道具锁";
            if(target.Count!=1 || !CraftBagRow(row,root,bag,to,target.ItemId)) return null;
            int output=AeternaCN.UpgradeTarget(essence,target.ItemId);
            reason="请按防具、首饰或特殊装备选择匹配的永恒系列辅助型传说装备";
            if(output==0 || !AllowedBagPosition(row,output,to) || EquipmentMetadata.Rarity(target.ItemId)!=6 ||
                EquipmentMetadata.Rarity(output)!=4 || EquipmentMetadata.WornSlot(output)<0 ||
                EquipmentMetadata.WornSlot(output)!=EquipmentMetadata.WornSlot(target.ItemId)) return null;

            reason="这件装备的打造或登记记录已变化，请重新打开背包";
            if(root["equipment_craft"] is not (null or JsonObject) ||
                root["change_ability"] is not (null or JsonObject)) return null;
            CraftState? craft;
            try { craft=GetCraftState(row).GetValueOrDefault(to); }
            catch(System.Text.Json.JsonException) { return null; }
            var ability=GetChangeAbility(row).GetValueOrDefault(to);
            if((craft!=null && (craft.Item!=target.ItemId || craft.GrowthUntil!=0 || craft.PrivilegeLease!=0)) ||
                (ability!=null && ability.Item!=target.ItemId)) return null;
            // Keep the old piece in its slot. WriteReceivedItems would clear that slot's attributes.
            string key=to.ToString();
            if(craft==null && root["equipment_craft"] is JsonObject entries && entries.ContainsKey(key)) return null;
            if(craft!=null)
            {
                if(root["equipment_craft"]?[key] is not JsonObject entry) return null;
                entry[nameof(CraftState.Item)]=output;
            }
            if(root["change_ability"]?[key]!=null && ability==null) return null;
            bag[bag.FindIndex(i=>i.Slot==to)]=(to,output,1L);
            string state=WithInventory(root.ToJsonString(),bag);
            if(ability!=null) state=WithChangeAbility(state,to,(uint)output,ability.Packed);
            state=UpdateRegisteredGear(row,state,to,(uint)output);
            reason="升级没有保存，请稍后重试";
            var next=row with {StateJson=state};
            if(!GetInventory(next).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
            // hc_Ilrustrea_EquipmentBoo_167 excludes equipment obtained by upgrading.
            if(AeternaCN.Page(output)==0)return CommitCharacterState(row,state);
            var team=AdventureData(row.AccountId);
            var profile=team.Expedition??new AeternaProgress();
            var book=(profile.Book??AeternaCollection.Empty).Register([output]);
            if(!book.Valid)return null;
            return CommitTeamAndCharacter(row,team with {Expedition=profile with {Book=book}},state,row.Level);
        }
    }
}
