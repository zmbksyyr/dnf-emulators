using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
namespace FreshRoot;

internal static partial class AeternaCN
{
    internal sealed record Destination(uint Area,int X,int Y,string Place);

    // [ilrustrea way point] specifies an area of town 47, not a dungeon or a spawn id.
    internal static Destination Waypoint(long item) => item switch
    {
        490019565 => new(54,1531,392,"黄金平原"),
        490019566 => new(18,524,307,"迷失沙漠"),
        490019567 => new(33,946,468,"刀刃溪谷"),
        490019568 => new(49,729,372,"黑风之森"),
        _ => null
    };
}

internal sealed partial class AdventureLedger
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public List<ushort> Backgrounds {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort SelectedBackground {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte BackgroundGroup {get;set;}
}

public sealed partial class CharStore
{
    internal static readonly Dictionary<long,uint> Books=new()
    {
        [10149044]=3104,
        [10149045]=3105,
        [10149046]=3106,
        [10149047]=3107,
        [10149048]=3108,
        [10149049]=3109,
        [10149050]=3110,
        [10149051]=3111,
        [10149052]=3112,
        [10149053]=3103,
        [10149054]=3113,
        [10149055]=3102,
        [10149056]=3100,
        [10149057]=3101,
        [10149058]=3114,
        [10149059]=3115,
        [10149060]=3116,
        [10149061]=3117,
        [10149062]=3118,
        [10149063]=3119,
        [10149064]=3120,
        [10149065]=3121,
        [10149066]=3122,
        [10149067]=3123,
        [10149068]=3124,
        [10149069]=3125,
        [10149070]=3126,
        [10149071]=3127,
        [10149072]=3128,
        [10149073]=3129,
        [10149074]=3130,
        [10149075]=3131,
        [10149076]=3132,
        [10149077]=3133,
        [10149078]=3134,
        [10149079]=3135,
        [10149080]=3136,
        [10149081]=3137,
        [10149082]=3138,
        [10149083]=3139,
        [10149084]=3140,
        [10149085]=3141,
        [10149086]=3142,
        [10149087]=3143,
        [10149088]=3144,
        [10160467]=2905,
        [10160468]=2906,
        [10160469]=2907,
        [10162995]=6141,
        [10162996]=6142,
        [10162997]=6143,
        [10162998]=6144,
        [10317368]=6157
    };
    internal static readonly HashSet<uint> BookIds=Books.Values.ToHashSet();
    internal static HashSet<uint> ReadBooks(CharRow row) =>
        row.StateJson.Contains("\"story_books\"") ? JsonNode.Parse(row.StateJson)["story_books"]?.Deserialize<HashSet<uint>>()??[] : [];
    internal static ushort Background(long item)=>item switch {490023515=>5,490710904=>8,_=>0};
    internal static uint Hatch(long item)=>item switch
    {
        2681358=>2681359,2747354=>63291,100330807=>100330806,100980071=>100990088,_=>0
    };

    internal CharRow HatchEgg(CharRow row,ushort slot,uint item,uint serial)
    {
        if(slot>=160 || Hatch(item)==0 || serial==0)return null;
        var pets=PetInventory.Read(row);
        int i=pets.FindIndex(p=>p.Slot==slot && p.Item==item && p.Serial==serial);
        if(i<0 || pets.Count(p=>p.Serial==serial || p.Slot==slot)!=1)return null;
        var node=JsonNode.Parse(row.StateJson);
        // Change only the template. Preserve unknown fields, serial and any binding metadata.
        node["pet_inventory"][i]["Item"]=Hatch(item);
        return CommitCharacterState(row,node.ToJsonString());
    }

    internal CharRow ConsumeFifth(CharRow row,ushort slot,long item)
    {
        lock(_gate)
        {
            if(!AllowedBagPosition(row,item,slot) || FindCharacter(row.Id)!=row)return null;
            var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
            if(root==null)return null;
            if(Books.TryGetValue(item,out uint id))
            {
                if(ListCharacters(row.AccountId).Any(p=>GetAcceptedQuests(p).Contains(id) ||
                    GetCompletedQuests(p).Contains(id) || ReadBooks(p).Contains(id)))return null;
                var books=ReadBooks(row);
                books.Add(id);
                root["story_books"]=JsonSerializer.SerializeToNode(books.Order());
                if(!QuestCatalog.Available(row with {StateJson=root.ToJsonString()}).Contains(id))return null;
            }
            else if(AeternaCN.Waypoint(item) is {} target)
            {
                if((ExpeditionProfile(row)?.Level??0)<AeternaCN.AreaLevel(target.Area))return null;
            }
            else if(Background(item)==0)return null;
            string state=WriteReceivedItems(row,root.ToJsonString(),bag);
            if(state==null)return null;
            if(Background(item)==0)return CommitCharacterState(row,state);
            var team=AdventureData(row.AccountId);
            var list=team.Data.Backgrounds??=[];
            if(list.Contains(Background(item)))return null;
            list.Add(Background(item));
            return CommitTeamAndCharacter(row,team,state,row.Level);
        }
    }

    internal byte[] RosterImages(string account,byte[] choice=null)
    {
        lock(_gate)
        {
            var team=AdventureData(account);
            var data=team.Data;
            ushort[] owned=(data.Backgrounds??[]).Where(i=>i is 5 or 8).Distinct().Order().ToArray();
            bool Allowed(byte group,ushort id)=>group==0 && id<=5 || group==1 && owned.Contains(id);
            if(choice is {Length:3} && Allowed(choice[0],BitConverter.ToUInt16(choice,1)) &&
                ListCharacters(account).FirstOrDefault() is {} actor)
            {
                data.BackgroundGroup=choice[0];
                data.SelectedBackground=BitConverter.ToUInt16(choice,1);
                if(CommitTeamAndCharacter(actor,team,actor.StateJson,actor.Level)==null)return RosterImages(account);
            }
            var packet=new byte[4+7*owned.Length];
            if(Allowed(data.BackgroundGroup,data.SelectedBackground))
            {
                packet[0]=data.BackgroundGroup;
                BitConverter.GetBytes(data.SelectedBackground).CopyTo(packet,1);
            }
            foreach(ushort id in owned)
            {
                int offset=4+7*packet[3]++;
                packet[offset]=1;
                BitConverter.GetBytes(id).CopyTo(packet,offset+1);
                BitConverter.GetBytes(int.MaxValue).CopyTo(packet,offset+3);
            }
            return packet;
        }
    }
}

public sealed partial class GameServer
{
    private async Task<bool> RouteFifthAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(op is 17 or 416 && body.Length>0 && body[0]==77)
        {
            await ExpeditionSpeechAsync(stream,s,op,body);
            return true;
        }
        if(op==1530)
        {
            if(CurrentPlayer(s) && !EpicReplay(s,op,s.EpicSequence) && _store.BlockMemo(s.Selected,body) is {} memo)
            {
                RememberEpic(s,op,s.EpicSequence);
                ApplyTicketRow(s,memo);
            }
            return true;
        }
        if(op==1937)
        {
            if(CurrentPlayer(s) && !EpicReplay(s,op,s.EpicSequence))
            {
                RememberEpic(s,op,s.EpicSequence);
                await ChooseDanjinEpicAsync(stream,s,body);
            }
            return true;
        }
        if(op is >=1938 and <=1942)
        {
            await NeoActionAsync(stream,s,op,body);
            return true;
        }
        if(await RouteTrialAsync(stream,s,op,body))return true;
        if(op==211 && ExpeditionChannel(s)){await SelectExpeditionDisguiseAsync(stream,s,body);return true;}
        if(op==212 && body.Length==0 && ExpeditionChannel(s)){await ClearExpeditionDisguiseAsync(stream,s);return true;}
        if(op==1956){await JarWindowAsync(stream,s,body);return true;}
        if(op==1723)
        {
            int category=body.Length==2?BitConverter.ToInt16(body):0;
            bool ok=category>0 && !s.ChallengeVisitor && StandardEquipmentTown(s) &&
                _store.ChallengeProgress(s.Selected,category)!=null;
            await SendAsync(stream,s,1,op,ok?Packets.Ack(body):Packets.Fail(20),"adventure-category");
            if(ok)await PublishChallengesAsync(stream,s);
            return true;
        }
        if(op is 1632 or 1633 or 1769)
        {
            await PrivilegeAsync(stream,s,op,body);
            return true;
        }
        if(op==1724)
        {
            if(s.Authed && s.Account!=null && s.Selected==null && s.Phase=="CharacterList")
                await SendAsync(stream,s,0,1767,_store.RosterImages(s.Account,body),"background1767");
            return true;
        }
        if(op==494)
        {
            if(body.Length is 3 or 4 && (body.Length==3 || body[3]<=1) && StandardEquipmentTown(s) &&
                s.Town==38 && s.Area==1 && !BladeSongRestricted(s) && !EpicReplay(s,op,s.EpicSequence) &&
                s.Selected is {} before && _store.UseCareerBook(before,BitConverter.ToUInt16(body),body[2],out _) is {} changed)
            {
                RememberEpic(s,op,s.EpicSequence);
                ApplyTicketRow(s,changed);
                await SendCraftChangesAsync(stream,s,before);
                await SendCareerStateAsync(stream,s);
                await SendAsync(stream,s,1,494,Packets.Ack(),"career494");
                await SendSkillSwitchAsync(stream,s,"career1361");
                await SendAsync(stream,s,0,21,Packets.QuestList(changed.Level,QuestCatalog.GuidanceOffers(changed)),"career21");
            }
            else await SendAsync(stream,s,1,494,Packets.Fail(20),"career-denied");
            return true;
        }
        if(op is not (44 or 507) || s.Selected is not {} row || body.Length<3)return false;
        ushort slot=BitConverter.ToUInt16(body);
        uint code=body.Length>=11?BitConverter.ToUInt32(body,7):0;
        uint serial=body.Length>=7?BitConverter.ToUInt32(body,3):0;
        bool pet=op==44 && body[2]==7;
        long item=pet?PetInventory.Read(row).FirstOrDefault(p=>p.Slot==slot)?.Item??0:
            CharStore.GetInventory(row).FirstOrDefault(i=>i.Slot==slot).ItemId;
        if(op==44 && !pet && (NeoDimensionCN.Jar(item) || NeoDimensionCN.Tickets.ContainsKey(item)))
        {
            await NeoActionAsync(stream,s,op,body,slot,item);
            return true;
        }
        if(op==44 && !pet && item==10316420)
        {
            if(body.Length==15 && body[2]==0 && code==item && StandardEquipmentTown(s) &&
                !EpicReplay(s,44,s.EpicSequence) && _store.ResetPit(row,slot) is {} next)
            {
                RememberEpic(s,44,s.EpicSequence);
                await ConfirmExpeditionItemAsync(stream,s,row,next,slot,serial,item);
            }
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"pit-reset-denied");
            return true;
        }
        if(op==44 && !pet && (AeternaCN.DisguisePotion(item) || item is >=490019558 and <=490019564 or
            >=490019763 and <=490019766 or 490019768 or 490019769 or 490019772))
        {
            await ExpeditionSupplyAsync(stream,s,slot,item,body);
            return true;
        }
        static bool Managed(long n)=>CharStore.Background(n)!=0 || CharStore.Books.ContainsKey(n) ||
            AeternaCN.Waypoint(n)!=null || CharStore.Hatch(n)!=0 || AeternaCN.Essence(n) || AeternaCN.OutfitBox(n) ||
            n is 490025098 or 490026070 or 490026071 or 490019630;
        if(!Managed(item) && !(op==44?Managed(code):code==242))return false;
        var target=AeternaCN.Waypoint(item);
        CharRow saved=null;
        if(CurrentPlayer(s) && s.Phase=="Town" && s.SpecialRunKind==0 && !IsDuelChannel(s) && !EpicReplay(s,op,s.EpicSequence))
        {
            RememberEpic(s,op,s.EpicSequence);
            if(op==44 && item==490025098 && code==item && body.Length==15 && body[2]==0 &&
                StandardEquipmentTown(s) && s.Town==38 && s.Area==1 && row.Level==100 && !BladeSongRestricted(s))
            {
                await SendAsync(stream,s,1,44,[1,..body[..11]],"career-preview");
                await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item,CharStore.GetInventory(row).First(i=>i.Slot==slot).Count),"career-keep");
                return true;
            }
            if(op==507 && body.Length==19 && body[2]==0 && serial==0 && code==136 && AeternaCN.Essence(item) &&
                BitConverter.ToUInt32(body,11)==0)
                saved=_store.UpgradeExpeditionGear(row,slot,item,BitConverter.ToInt32(body,15),out _);
            if(op==507 && body.Length==19 && body[2]==0 && serial==0 && code==242 &&
                BitConverter.ToUInt64(body,11)==0 && CharStore.Background(item)!=0 && StandardEquipmentTown(s)
                && !ExpeditionChannel(s) && !(s.Town==38 && s.Area==1))
                saved=_store.ConsumeFifth(row,slot,item);
            if(op==44 && body.Length==15 && (code==item || code==0))
            {
                if(pet && code==item)saved=_store.HatchEgg(row,slot,code,serial);
                else if(body[2]==0 && (CharStore.Books.ContainsKey(item) ||
                    target!=null && ExpeditionTown(s) && s.Expedition==null && s.Area!=target.Area &&
                    s.PotionReadyAt.GetValueOrDefault(100)<=Environment.TickCount64))
                    saved=_store.ConsumeFifth(row,slot,item);
            }
        }
        if(saved==null)
        {
            if(op==507)await SendTicket507FailAsync(stream,s,slot,code);
            else await SendAsync(stream,s,1,44,Packets.Fail(20),"fifth-denied");
            return true;
        }
        ApplyTicketRow(s,saved);
        if(op==507)
        {
            await SendAsync(stream,s,1,507,[1,..body[..2],0,..body[7..11]],"learn-background");
            await SendCraftChangesAsync(stream,s,row);
            if(code==136)await SendSkillSwitchAsync(stream,s,"essence1361");
        }
        else if(pet)
        {
            await SendAsync(stream,s,1,44,[1,..body[..11]],"hatch");
            await SendPetsAsync(stream,s);
        }
        else
        {
            if(target!=null)
            {
                s.PotionReadyAt[100]=Environment.TickCount64+5000;
                s.ChannelEntryAreaPending=false;
                s.Area=target.Area;s.X=target.X;s.Y=target.Y;
            }
            await ConfirmExpeditionItemAsync(stream,s,row,saved,slot,serial,item);
            if(target==null)await SendAsync(stream,s,0,21,Packets.QuestList(saved.Level,QuestCatalog.GuidanceOffers(saved)),"book21");
            else
            {
                await SendTownAreaAsync(stream,s);
                await SendExpeditionFieldAsync(stream,s,true);
            }
        }
        return true;
    }
}
