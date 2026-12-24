using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace FreshRoot;

// Frozen from this server's Script.pvf. No reward IDs supplied by a client are trusted.
public static partial class GiftCatalog
{
    internal sealed class MissingMaterial(long item, long required) : InvalidOperationException($"Gift material is insufficient: {item} x{required}")
    {
        public string Hint => item == 490707211
            ? $"开启礼盒需要{required}张金秋花篮装扮凭证，请检查材料栏和邮箱。"
            : $"开启礼盒需要材料 {item} ×{required}，请检查数量和锁定状态。";
    }
    private static readonly Lazy<Dictionary<long,string>> Kinds = new(() => EquipmentCatalog.Kinds);
    public static bool IsTitle(long id) => Kinds.Value.TryGetValue(id, out var kind) && kind == "[title name]";
    public static bool IsCreature(long id) => Kinds.Value.TryGetValue(id, out var kind) && kind.Contains("creature");
    public static int AvatarSlot(long id)
    {
        if(!Kinds.Value.TryGetValue(id,out var kind))return -1;
        string[] slots={"hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar","waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar"};
        return Array.IndexOf(slots,kind.Trim('[',']'));
    }
    public sealed record Reward(long Item,long Count,string Kind,int Model=3,int Ability=0,int Upgrade=0,int Separate=0);
    public sealed record Plan(ushort Slot,long Source,List<(int Slot,long ItemId,long Count)> Inventory,
        List<(int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability)> Avatars,
        List<Reward> Rewards,List<int> NewAvatarSlots)
    {
        public int GoldDelta {get;init;}
        public List<long> DeferredItems {get;init;}=new();
        public List<PetItem> Pets {get;init;} = new(); public uint OpenCount {get;init;}=1; public Dictionary<int,string> InitialSockets {get;init;} = new(); public List<(long Item,long Count)> Medals {get;init;} = new(); public Dictionary<int,CharStore.CraftState> Craft {get;init;} = new(); public List<CharStore.TalismanItem> Talismans {get;init;} = new(); }
    // 110 规则：礼盒时装的创建模型为 4 时自带 [avatar type select] 第 4 行预开孔。
    private static string AvatarInitialSocketHex(Reward reward)
    {
        if(reward.Kind!="avatar" || reward.Model!=4)return "";
        var sockets=EmblemCatalog.Current.InitialSockets(reward.Item);
        return sockets.Length==0?"":Convert.ToHexString(sockets);
    }
    // Values may contain bracketed quoted strings, so delimit only a tag at line start.
    private static string Section(string text,string tag)
    {
        var m=Regex.Match(text,@"(?m)^\["+Regex.Escape(tag)+@"\]\s*\r?\n(.*?)(?=^\[|\z)",RegexOptions.Singleline|RegexOptions.Multiline);
        return m.Success?m.Groups[1].Value.Trim():"";
    }
    private static long[] Numbers(string text)
    {
        var cells=text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
        return cells.Select(c=>long.TryParse(c,out var n)?n:throw new InvalidDataException("Gift contains a nonnumeric reward field")).ToArray();
    }
    private static readonly HashSet<long> CreatureConsumableIds = new(){ 24L, 25L, 26L };
    public static bool IsCreatureConsumable(long id) => CreatureConsumableIds.Contains(id);
    public static bool IsCreatureArtifact(long id) => Kinds.Value.TryGetValue(id, out var kind) && kind.Contains("artifact");
    // Pet artifacts are worn on fixed native slots: red 27, blue 28, green 29.
    public static int ArtifactWornSlot(long id)
    {
        if(!Kinds.Value.TryGetValue(id,out var kind))return -1;
        return kind.Trim('[',']') switch{"artifact red"=>27,"artifact blue"=>28,"artifact green"=>29,_=>-1};
    }
    private static string Kind(long id,string declared)
    {
        if(id>0 && id<=uint.MaxValue && CharStore.PetCapsules.ContainsKey((uint)id))return "creature";
        // 复活币（道具 1/42）无论礼包池声明为 etc/stackable/cera，都发放到复活币货币槽（slot 1）。
        // 42（stackable/cash/coin_general.stk）在本客户端没有可右键使用的动作，作为背包物品只会
        // 占格且无法使用，按 110 参考实现直接记入复活币货币（1 个 42 = 1 个复活币）。
        if(id is 1 or 42)return "coin";
        // 护石/符文不在装备列表内（或误落在装备目录），必须优先识别，才能进入护石栏发放分支。
        // Platinum selection boxes list avatar emblems under [equipment].
        if(CharStore.IsEmblemItem(id))return "emblem";
        if(CharStore.IsTalisman(id))return "talisman";
        if(CharStore.IsRune(id))return "rune";
        if(AvatarSlot(id)>=0)return "avatar";
        if(IsCreatureConsumable(id))return "creature_food";
        if(Kinds.Value.TryGetValue(id,out var kind))
        {
            if(kind.Contains("creature"))return "creature";
            if(kind.Contains("artifact"))return "creature_artifact";
            if(kind.Contains("avatar"))throw new InvalidDataException("Unrecognized special avatar kind: "+kind);
            return "equipment";
        }
        return declared;
    }
    internal static bool RetiredEventItem(long item) => item is 490016725 or 490021624;
    public static bool Contains(long id)=>Definition(id,out _);
    // 满级邮件发放的礼盒：免费开启，忽略 PVF 的 [need material] 材料要求。
    private static readonly HashSet<long> IssuedFreeBoxes=new(){CharStore.HighestWeaponBox,CharStore.HighestArmorBoxCloth,CharStore.HighestArmorBoxLeather,CharStore.HighestArmorBoxLight,CharStore.HighestArmorBoxHeavy,CharStore.HighestArmorBoxPlate,CharStore.HighestAccessoryBox,CharStore.HighestSpecialBox};
    public static Plan Build(CharRow row,byte[] body,ushort opcode,long now)
    {
        if(opcode==510||body.Length<6)return BuildOne(row,body,opcode,now);
        uint count=BitConverter.ToUInt32(body,2);
        if(count is <1 or >100)throw new InvalidDataException("Gift batch count must be between one and one hundred");
        if(count==1)return BuildOne(row,body,opcode,now);
        long source=CharStore.GetInventory(row).FirstOrDefault(x=>x.Slot==BitConverter.ToUInt16(body)).ItemId;
        if(IsJar(source)||IsFixedUse(source)||source is 10307159 or 10309136 or 10309139 or 10309141)
            throw new InvalidDataException("Open these items one at a time");
        var single=(byte[])body.Clone();BitConverter.GetBytes(1u).CopyTo(single,2);
        var batchCraft=new Dictionary<int,CharStore.CraftState>();Plan final=null;var rewards=new List<Reward>();var slots=new List<int>();var initialSockets=new Dictionary<int,string>();var medals=new List<(long Item,long Count)>();
        for(int i=0;i<count;i++){
            final=BuildOne(row,single,opcode,now);rewards.AddRange(final.Rewards);slots.AddRange(final.NewAvatarSlots);medals.AddRange(final.Medals);
            foreach(var kv in final.Craft)batchCraft[kv.Key]=kv.Value;
            foreach(var kv in final.InitialSockets)initialSockets[kv.Key]=kv.Value;
            if(rewards.Count>4096)throw new InvalidDataException("Gift batch contains too many rewards");
            row=CharStore.PreviewGift(row,final);
        }
        return final with{Craft=batchCraft,Rewards=rewards,NewAvatarSlots=slots,OpenCount=count,InitialSockets=initialSockets,Medals=medals};
    }
    private static Plan BuildOne(CharRow row,byte[] body,ushort opcode,long now)
    {
        if(body.Length<3)throw new InvalidDataException("Gift request is truncated");
        ushort slot=BitConverter.ToUInt16(body,0);
        var inventory=CharStore.GetInventory(row).ToList();
        var source=inventory.SingleOrDefault(i=>i.Slot==slot);
        bool outfit=AeternaCN.OutfitBox(source.ItemId);
        if(source.ItemId<=0 || source.Count<1 || !Definition(source.ItemId,out var text) && !outfit)
            throw new InvalidDataException("No gift definition for the item in this slot");
        // [set disjoint instance type] 只是成长型圣物礼盒的语义标记（所产装备为互斥实例：
        // 不可分解/合成，装备脚本自身已带 [impossible contents] disjoint 与 [usable period] 30）；
        // [set epic exchange instance type] 同样只是给产出的史诗装备打"可/不可用于黑暗灵魂转换器"
        // 的语义标记，装备携带的字段由脚本自身决定。两者都不影响服务端开盒与发奖，不再拒绝。
        if(outfit)text="";
        if(opcode is 27 or 44 && !IsJar(source.ItemId)&&!IsFixedUse(source.ItemId))
            throw new InvalidDataException("Wrong consumable type");
        if(CharStore.IsLockedForOpening(row,slot))throw new InvalidDataException("Source item is locked");
        int goldDelta=0;
        var deferred=new List<long>();
        foreach(var policy in new[]{"usable date","enable period","usable count","use limit","set ban transport stone"})
            if(!(policy=="set ban transport stone" && RestrictedChoiceBox(source.ItemId)) && Regex.IsMatch(text,@"(?m)^\["+Regex.Escape(policy)+@"\]"))
                throw new InvalidDataException("Gift requires an unavailable source policy: "+policy);
        string minimum=Section(text,"minimum level"),maximum=Section(text,"maximum level");
        if((int.TryParse(minimum,out var min)&&row.Level<min)||(int.TryParse(maximum,out var max)&&row.Level>max))
            throw new InvalidDataException("Character level does not meet this gift's requirement");
        // [need material] <道具ID> <数量> ...：开盒时会校验并扣除这些材料。
        // 满级邮件发放的最高天礼盒（CharStore.Level100Mail）是服务端自己发出的，
        // 其 PVF 材料要求（诺斯匹斯的文书 10313056 ×400）属于官服的兑换途径，
        // 若照常校验，免费的礼盒会全部被拒，且客户端只会提示“物品栏空间不足”。
        long[] need=source.ItemId==490022823||Stella21.Items.Any(x=>x.Id==source.ItemId)||SeasonCatalog.Purchased(source.ItemId)||IssuedFreeBoxes.Contains(source.ItemId)||Section(text,"need material").Length==0?Array.Empty<long>():Numbers(Section(text,"need material"));
        // NPC purchases already consumed this exact item price. Never waive unrelated recipe inputs.
        if(need.Length>0 && (NpcShopCatalog.Current.MatchesMaterialPrice(source.ItemId,need) ||
            IsIssuedReward(row,source.ItemId,need))) need=[];
        // The spring package supplies two boxes and two cubes. Older builds spent both
        // cubes on the first box. Still require and consume one actual box per selection.
        if(source.ItemId==490710478 && need is [490710480,2])
            need=inventory.Any(x=>x.ItemId==490710480 && x.Count>0)?[490710480,1]:[];
        if(need.Length%2!=0 || need.Any(v=>v<=0))throw new InvalidDataException("Malformed gift material list");
        for(int i=0;i<need.Length;i+=2)
            if(inventory.Where(x=>x.ItemId==need[i]).Sum(x=>x.Count)<need[i+1])
                throw new MissingMaterial(need[i],need[i+1]);
        string type=Section(text,"stackable type");
        var rewards=new List<Reward>();
        if(outfit)
        {
            if(opcode==510 || body.Length!=46 || BitConverter.ToUInt32(body,2)!=1 || body[44]!=0 || body[45]!=0)
                throw new InvalidDataException("Invalid outfit request");
            // Client builds encode the outfit variant in either category or colour.
            if(body[6]!=0&&body[7]!=0)throw new InvalidDataException("Invalid outfit group");
            var set=AeternaCN.Outfits.SingleOrDefault(x=>x.Box==source.ItemId && x.Choice==(body[6]|body[7]));
            if(set==null)throw new InvalidDataException("Unknown outfit");
            for(int i=0;i<9;i++)rewards.Add(new(BitConverter.ToUInt32(body,8+i*4),1,"avatar"));
            if(!set.Items.ToHashSet().SetEquals(rewards.Select(x=>(int)x.Item)))throw new InvalidDataException("Wrong outfit");
        }
        else if(IsJar(source.ItemId)||IsFixedUse(source.ItemId))
        {
            if(opcode==510||body.Length!=6||BitConverter.ToUInt32(body,2)!=1)
                throw new InvalidDataException("Invalid consumable use");
            if(Extras.Value.Jars.TryGetValue(source.ItemId,out var jar))goldDelta=ReadJar(row,jar,rewards);
            else if(source.ItemId==490023114)rewards.Add(new(490022976,2000,"stackable"));
            else ReadRandom(text,rewards,row);
        }
        else if(opcode==510)
        {
            if(body.Length!=3 || body[2]!=0 || (!type.StartsWith("`[usable cera package]`") && !(type.StartsWith("`[cera package]`") && CashShopCatalog.WeddingJobs.Keys.Any(id=>CashShopCatalog.Offers[id].Item==source.ItemId))))
                throw new InvalidDataException("Invalid fixed package request");
            ReadFixed(text,rewards,row);
        }
        else
        {
            if(body.Length<6 || BitConverter.ToUInt32(body,2)!=1)throw new InvalidDataException("Gift opens must be one complete transaction");
            text=ChoiceCatalog(source.ItemId,text);
            if(text.Contains("[booster select category]"))
                ReadSelection(text,body,rewards,source.ItemId,row);
            else if(text.Contains("[booster info]") && !type.Contains("cera package"))
            {
                if(body.Length!=6 && !(body.Length==8 && body[6]==0 && body[7]==0))throw new InvalidDataException("Random gift must not contain client-chosen rewards");
                ReadRandom(text,rewards,row);
            }
            else throw new InvalidDataException("Item is not a booster gift");
        }
        if(goldDelta>0&&CharStore.GetGold(row)>int.MaxValue-goldDelta)throw new InvalidDataException("Gold limit");
        bool largePack=source.ItemId is 10307159 or 10309136 or 10309139 or 10309141;
        if(largePack && row.StateJson.Contains("pending_box_items"))
            throw new InvalidDataException("Collect pending items first");
        rewards.RemoveAll(r=>RetiredEventItem(r.Item));
        for(int i=0;i<rewards.Count;i++){var mapped=ExpansionCatalog.UsableGrantVariant(rewards[i].Item);if(mapped!=rewards[i].Item)rewards[i]=rewards[i] with{Item=mapped};}
        if(rewards.Count==0 || rewards.Count>4096 || rewards.Any(r=>(r.Item<=0 && r.Kind!="gold") || r.Item>=uint.MaxValue || r.Count<1 || r.Count>int.MaxValue))
            throw new InvalidDataException("Invalid gift reward identity or count");
        // Plan every row first. Failure leaves both the source and all rewards untouched.
        if(outfit)inventory=CharStore.PlanExpeditionOutfit(row,slot,source.ItemId,rewards);
        else
        {
        int at=inventory.FindIndex(i=>i.Slot==slot);
        if(source.Count==1)inventory.RemoveAt(at);else inventory[at]=(slot,source.ItemId,source.Count-1);
        }
        for(int i=0;i<need.Length;i+=2)
        {
            long left=need[i+1];
            foreach(var material in inventory.Where(x=>x.ItemId==need[i]&&!CharStore.IsLockedForOpening(row,x.Slot)).OrderBy(x=>x.Slot).ToList())
            {
                if(left<=0)break;
                int take=(int)Math.Min(left,material.Count);
                long keep=material.Count-take;
                int materialAt=inventory.IndexOf(material);
                if(keep<=0)inventory.RemoveAt(materialAt);else inventory[materialAt]=(material.Slot,material.ItemId,keep);
                left-=take;
            }
            if(left!=0)throw new MissingMaterial(need[i],need[i+1]);
        }
        // Apply rewards only after validating and deducting the full opening cost.
        var avatars=CharStore.GetAvatarInventory(row).ToList();var added=new List<int>();var pets=PetInventory.Read(row);var initialSockets=new Dictionary<int,string>();
        var talismans=CharStore.GetTalismanItems(row).ToList();
        var craftAdds=new Dictionary<int,CharStore.CraftState>();
        var medalGrants=new List<(long Item,long Count)>();var medalBag=CharStore.GetMedals(row);
        foreach(var reward in rewards)
        {
            if(EpicPieceCN.SelectBox(source.ItemId))
            {
                if(reward.Kind!="stackable" || !EpicPieceCN.ValidGift(source.ItemId,reward.Item,reward.Count))
                    throw new InvalidDataException("Invalid epic piece selection");
                continue;
            }
                        if(reward.Kind is "gold" or "premium" || reward.Item==CharStore.HappyTokenItem)continue;
                        if(reward.Kind is "talisman" or "rune")
                        {
                            // 护石进护石栏 0..79（随机 3 个 1..5 符文气息孔），符文进 80..319。
                            // 与打开护石盒 OpenGuideTalismanBox/合成池使用同一套 talisman_inventory 存储。
                            for(long n=0;n<reward.Count;n++)
                            {
                                int free=reward.Kind=="talisman"
                                    ? CharStore.FirstFreeSlot(talismans.Select(t=>t.Slot).ToHashSet(),0,79)
                                    : CharStore.FirstFreeSlot(talismans.Select(t=>t.Slot).ToHashSet(),80,319);
                                if(free<0)throw new InvalidDataException("Talisman inventory is full");
                                talismans.Add(new CharStore.TalismanItem(free,(uint)reward.Item,reward.Kind=="talisman"?RandomTalismanCamps():new byte[3]));
                            }
                            continue;
                        }
                        if(MedalDaphne.Dedicated(reward.Item))
                        {
                            var trial=medalBag.Select(x=>x with{}).ToList();
                            if(!CharStore.TryAddMedals(trial,new[]{(reward.Item,reward.Count)}))
                                throw new InvalidDataException("Medal inventory is full");
                            medalBag=trial;medalGrants.Add((reward.Item,reward.Count));continue;
                        }
                        if(reward.Kind=="coin"){long balance=inventory.Where(i=>i.ItemId==1).Sum(i=>i.Count);inventory.RemoveAll(i=>i.ItemId==1);inventory.Add((1,1,checked(balance+reward.Count)));continue;}
            if(reward.Kind=="creature")
            {
                for(long n=0;n<reward.Count;n++)
                {
                    int free=CharStore.FirstFreeSlot(pets.Where(p=>p.Slot>=0&&p.Slot<=159).Select(p=>p.Slot).ToHashSet(),0,159);
                    if(free<0)throw new InvalidDataException("Pet inventory is full");
                    uint serial=checked(pets.Where(p=>PetInventory.IsCreatureSlot(p.Slot)).Select(p=>p.Serial).DefaultIfEmpty(0u).Max()+1);
                    pets.Add(new PetItem(free,(uint)reward.Item,serial));
                }
                continue;
            }
            if(reward.Kind=="creature_artifact")
            {
                for(long n=0;n<reward.Count;n++)
                {
                    int free=CharStore.FirstFreeSlot(pets.Where(p=>PetInventory.IsArtifactSlot(p.Slot)).Select(p=>p.Slot).ToHashSet(),160,215);
                    if(free<0)throw new InvalidDataException("Pet artifact inventory is full");
                    pets.Add(new PetItem(free,(uint)reward.Item,1u));
                }
                continue;
            }
            if(reward.Kind=="creature_food")
            {
                int existingFood=pets.FindIndex(p=>PetInventory.IsFoodSlot(p.Slot)&&p.Item==(uint)reward.Item);
                if(existingFood>=0)
                {
                    var oldFood=pets[existingFood];
                    long total=checked((long)oldFood.Serial+reward.Count);
                    if(total>int.MaxValue)throw new InvalidDataException("Pet food stack capacity exceeded");
                    pets[existingFood]=oldFood with{Serial=(uint)total};
                }
                else
                {
                    int free=CharStore.FirstFreeSlot(pets.Where(p=>PetInventory.IsFoodSlot(p.Slot)).Select(p=>p.Slot).ToHashSet(),216,271);
                    if(free<0)throw new InvalidDataException("Pet food inventory is full");
                    pets.Add(new PetItem(free,(uint)reward.Item,(uint)reward.Count));
                }
                continue;
            }
            if(reward.Kind=="avatar")
            {
                // PVF avatar tuple field 3 is a socket-row index, not a duration.
                if(reward.Model is <0 or >65535)throw new InvalidDataException("Invalid avatar socket row");
                for(long count=0;count<reward.Count;count++)
                {
                    int free=CharStore.FirstFreeSlot(avatars.Select(a=>a.Slot).ToHashSet(),0,CharStore.GetAvatarCapacity(row)-1);
                    if(free<0)throw new InvalidDataException("Avatar inventory is full");
                    int ability=reward.Ability;
                    if(UniqueAvatars.Parts.TryGetValue(reward.Item,out var part))
                    {
                        ability=AvatarOptionRules.Repair(reward.Item,ability);
                        if(!part.Options.Contains(ability))throw new InvalidDataException("Invalid unique avatar option");
                    }
                    avatars.Add((free,reward.Item,3,now,1,ability));added.Add(free);
                    // The first beast set box lists permanent artifacts as model 3. Use their native socket layout.
                    var socketHex=AvatarInitialSocketHex(source.ItemId==490708162 && reward.Model==3 ? reward with { Model=4 } : reward);
                    if(socketHex.Length>0)initialSockets[free]=socketHex;
                }
            }
            else
            {
                if(reward.Kind is not ("etc" or "stackable" or "equipment" or "emblem" or "booster"))
                    throw new InvalidDataException("Unsupported gift reward kind: "+reward.Kind);
                bool equipment=reward.Kind=="equipment";
                int existing=equipment?-1:inventory.FindIndex(i=>i.ItemId==reward.Item && (reward.Kind!="emblem" || i.Slot is >=289 and <=360));
                if(existing>=0)
                {
                    var old=inventory[existing];long count=checked(old.Count+reward.Count);
                    if(count>int.MaxValue)throw new InvalidDataException("Reward stack capacity exceeded");
                    inventory[existing]=(old.Slot,old.ItemId,count);
                }
                else
                {
                    for(long n=0;n<(equipment?reward.Count:1);n++)
                    {
                        var range=equipment?(Start:9,End:64):reward.Kind=="emblem"?(Start:289,End:360):CharStore.CategoryRange(reward.Item);
                        if(CharStore.IsRune(reward.Item)||CharStore.IsTalisman(reward.Item))throw new InvalidDataException("Unsupported gift reward container");
                        var used=inventory.Select(i=>i.Slot).ToHashSet();
                        int last=largePack||IsJar(source.ItemId)
                            ? Math.Min(range.End,range.Start+23+CharStore.GetExpansionExtraSlots(row)):range.End;
                        int free=CharStore.FirstFreeSlot(used,range.Start,last);
                        if(free<0 && largePack){
                            // These four fixed packs contain 57-65 distinct items for a 56-slot tab.
                            if(deferred.Count>=64||reward.Count!=1)
                                throw new InvalidDataException("Main inventory is full");
                            deferred.Add(reward.Item);
                            continue;
                        }
                        if(free<0)throw new InvalidDataException("Main inventory is full");
                        inventory.Add((free,reward.Item,equipment?1:reward.Count));
                        if(equipment && (reward.Upgrade>0||reward.Separate>0))
                            craftAdds[free]=new CharStore.CraftState(reward.Item,Upgrade:reward.Upgrade,Forge:reward.Separate);
                    }
                }
            }
        }
        if(largePack&&deferred.Count==rewards.Count)throw new InvalidDataException("Main inventory is full");
        return new(slot,source.ItemId,inventory,avatars,rewards,added){GoldDelta=goldDelta,DeferredItems=deferred,Pets=pets,InitialSockets=initialSockets,Medals=medalGrants,Craft=craftAdds,Talismans=talismans};
    }
    // 护石随机符文气息：从 1..5 取三个不重复（与 CharStore.TalismanBoxes 的洗牌法一致）。
    private static byte[] RandomTalismanCamps()
    {
        var camps=new byte[]{1,2,3,4,5};
        for(int i=0;i<3;i++){int j=RandomNumberGenerator.GetInt32(i,5);(camps[i],camps[j])=(camps[j],camps[i]);}
        return camps[..3];
    }

    public static byte[] Opened(Plan plan)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        writer.Write((byte)1);writer.Write((byte)0);writer.Write((uint)plan.Source);writer.Write(plan.Slot);writer.Write(plan.OpenCount);writer.Write(0u);writer.Write((ushort)plan.Rewards.Count);
        foreach(var reward in plan.Rewards){writer.Write((uint)reward.Item);writer.Write((uint)reward.Count);writer.Write((byte)0);
            // Compass rows use neutral item flags in container 48.
            writer.Write(JadeInventory.IsCompass(reward.Item) ? (byte)0 : (byte)1);}
        return stream.ToArray();
    }
}
