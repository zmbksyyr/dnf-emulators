using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    internal async Task<object> WorkshopAsync(string operation,int characterId,JsonElement payload,string account=null)
    {
        await _testCommandGate.WaitAsync();
        try
        {
            var db=_store.PostgresUp;
            var row=_store.FindCharacter(characterId);
            if(db!=_store.PostgresUp)throw new InvalidDataException("角色存储发生变化");
            if(row==null || (account!=null && row.AccountId!=account))throw new InvalidDataException("角色不可用");
            if(account!=null && payload.GetProperty("action").GetString() is not ("list" or "info") &&
                (!payload.TryGetProperty("revision",out var revision)||revision.GetString()!=Revision(row)))
                throw new InvalidDataException("角色状态已变化，请重新读取角色");
            return WorkshopCore(operation,row,payload);
        }
        finally { _testCommandGate.Release(); }
    }

    private CharRow Machine(CharRow row,int slot,int gear)
    {
        if(slot is <9 or >64 || gear<=0 || CharStore.WornSlotForEquipment(gear) is <11 or >23 ||
            !CharStore.GetInventory(row).Any(i=>i.Slot==slot&&i.ItemId==gear&&i.Count==1))return null;
        var rewards=DisassemblyRewards((uint)gear,Random.Shared,out bool known);
        if(!known)return null;
        return _store.CommitDisassembly(row,[(ushort)slot],rewards,true).Row;
    }

    private CharRow OrderService(CharRow buyer,int ownerId,string token,int source,int list,int target,int item)
    {
        if(ownerId<=0||IsOnline(ownerId))return null;
        var db=_store.PostgresUp;
        var owner=_store.FindCharacter(ownerId);
        return db!=_store.PostgresUp?null:_store.UseStall(buyer,owner,token,source,list,target,item);
    }

    private static string Revision(CharRow row)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(row.Id+"|"+row.StateJson)));

    private object WorkshopCore(string operation,CharRow row,JsonElement payload)
        {

            string Str(string key)=>payload.TryGetProperty(key,out var v)?v.GetString()??"":"";
            int Num(string key,int fallback=0)=>payload.TryGetProperty(key,out var v)?v.GetInt32():fallback;
            var action=Str("action");
            if(action is not ("info" or "list") && IsOnline(row.Id))throw new InvalidDataException("请先让角色下线");
            if(operation=="guild")return _store.GuildAction(row,action,Num("guildId"),Num("target"),Str("text"),Num("amount"));
            int item=Num("item");
            if(action=="list")return Professions.Catalog.Value.Recipes.Where(x=>item==0||x.Key==item).ToDictionary(x=>x.Key,x=>x.Value);
            if(action!="info")
            {
                CharRow saved=action switch
                {
                    "post-avatar" when !IsOnline(Num("owner"))=>_store.PostAvatar(row,Num("source",-1),item,Num("owner")),
                    "claim-avatar"=>_store.CollectAvatar(row),
                    "transport-charm"=>_store.MoveAccountCargo(row,true,Num("source",-1),ushort.MaxValue,1,item,true).Row,
                    "seal-pet"=>_store.SealPet(row,Num("source",-1),Num("target",-1)),
                    "redeem"=>_store.RedeemMileage(row,[(uint)item],DateTimeOffset.UtcNow,out _),
                    "open-stall"=>_store.SetStall(row,true,Num("fee",-1)),
                    "close-stall"=>_store.SetStall(row,false,0),
                    "order"=>OrderService(row,Num("owner"),Str("token"),Num("source",-1),Num("list"),Num("target",-1),Num("gear")),
                    "machine"=>Machine(row,Num("target",-1),Num("gear")),
                    "extract"=>_store.ExtractExpert(row,Num("source",-1),Num("target",-1),Num("gear")),
                    "make-bead"=>_store.MakeBead(row,item,Num("source",-1)),
                    "bead" or "card"=>_store.EnchantEquipment(row,Num("source",-1),Num("list"),Num("target",-1),0,
                        action=="card" ? (item>0?item:-1):0),
                    _=>_store.ProfessionAction(row,action,item,Num("quantity",1))
                };
                row=saved
                    ??throw new InvalidDataException(action is "redeem" or "seal-pet" or "post-avatar" or "transport-charm" or "claim-avatar" ? "请检查积分、限购、材料、背包或金库空间，并确认目标角色已下线" : "请检查副职业、等级、配方、材料、目标槽位及背包空间");
            }
            using var state=JsonDocument.Parse(row.StateJson);
            var stalls=_store.ListAllCharacters().Where(x=>x.AccountId!=row.AccountId&&!IsOnline(x.Id)&&x.StateJson.Contains("expert_stall"))
                .Select(CharStore.ReadStall).Where(x=>x!=null).ToArray();
            return new {row.Name,stalls,
                mileage=_store.GetSeason(row.AccountId).Mileage,
                recipients=_store.ListCharacters(row.AccountId).Where(c=>c.Id!=row.Id).Select(c=>new{c.Id,c.Name}),
                parcels=CharStore.Parcels(row),
                postable=CharStore.GetAvatarInventory(row).Where(x=>x.Count==1&&x.Period==3&&CharStore.CanPostAvatar(x.ItemId)).Select(x=>new{x.Slot,x.ItemId}),
                sealable=PetInventory.Read(row).Where(p=>p.Slot is >=0 and <160 && CharStore.PetCapsules.ContainsKey(p.Item)).Select(p=>new{p.Slot,p.Item,p.Name,p.Level}),
                options=EquipmentEnchants.Equipped(row),revision=Revision(row),learned=Professions.Learned(System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)!.AsObject()),gold=CharStore.GetGold(row),
                job=state.RootElement.EnumerateObject().Where(p=>p.Name.StartsWith("expert_")).ToDictionary(p=>p.Name,p=>p.Value.Clone()),
                inventory=CharStore.GetInventory(row).Select(i=>new{i.Slot,i.ItemId,i.Count,name=Professions.Catalog.Value.Names.GetValueOrDefault((int)i.ItemId),tool=Professions.Catalog.Value.Tools.ContainsKey((int)i.ItemId),bead=Professions.Catalog.Value.Beads.ContainsKey((int)i.ItemId),card=Professions.Catalog.Value.BeadOutput.ContainsKey((int)i.ItemId)}),
                equipment=CharStore.GetEquipment(row).Select(e=>new{key=65536+e.EquipSlot,actor=CharStore.ActorSlotForEquipSlot(e.EquipSlot),e.ItemId}),
                enchanted=CharStore.GetCraftState(row).Where(x=>x.Value.EnchantCard!=0).ToDictionary(x=>x.Key,x=>x.Value.EnchantCard)};
        }
 }
