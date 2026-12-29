using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Serve100.Game;

/// <summary>租赁表里的一件装备：强化、锻造和附魔卡片都由资源表给出。</summary>
public sealed record LocalRentalPiece(uint Item,byte Upgrade,byte Forge,uint Card);
public interface ILocalRentalCatalog
{
    /// <summary>pcbangrentalservice.etc：本职业可选的网吧武器。</summary>
    ImmutableArray<LocalRentalPiece> Weapons(byte job);
    /// <summary>chn_privilegeservice.etc：本职业某个选项的主套装或增益套装，各 12 件。</summary>
    ImmutableArray<LocalRentalPiece> Privilege(byte job,byte choice,bool buff);
}
public interface ILocalRentalStore:ILocalTagItemStore
{
    /// <summary>活动中心设置的网吧档位：0 关闭，1 史诗，2 传说，3 普通。</summary>
    Task<int> ReadPcRoomTierAsync(CancellationToken token);
}

public enum LocalRentalKind:byte { View,LoginBox,EpicBox,Weapon,Privilege }
public sealed record LocalRentalCommand(LocalRentalKind Kind,byte Job=0,byte Choice=0,bool Buff=false):SessionCommand;
/// <param name="LoginReady">今天还能领登录礼盒。</param>
/// <param name="BoxReady">当前角色今天还能领租赁装备礼盒。</param>
public sealed record LocalPcRoomView(int Tier,bool LoginReady,bool BoxReady)
{
    public bool Epic=>Tier==1;
    public bool Rewards=>Tier is 1 or 2;
    public byte PremiumType=>Tier switch{1=>128,2=>129,3=>130,_=>0};
}
public sealed record LocalRentalOutcome(LocalRentalKind Kind,LocalPcRoomView? Room=null,string? Reason=null,bool Claimed=false,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,ImmutableArray<ushort> Slots=default):IModuleOutcome
{
    public string Status=>Assets is not null?"Saved":Reason is null?"View":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?[Account,Assets]:[];
}

/// <summary>账号文档 pcroom_state 里的领取记录，和后台重置使用相同字段。</summary>
public static class LocalPcRoomRules
{
    public const string Domain="pcroom_state";
    public const uint EpicLoginBox=490007905,LegendaryLoginBox=490007906,EpicEquipmentBox=490018656;
    public static string Day(DateTimeOffset now)=>now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).ToString("yyyy-MM-dd");
    private static JsonObject Read(string? text)=>text is null?[]:JsonNode.Parse(text)!.AsObject();
    private static bool Rented(JsonObject state,string day,int character)=>(string?)state["LegendaryRentalDay"]==day
        &&state["RentalCharacters"] is JsonArray rows&&rows.Any(r=>(int?)r==character);
    public static LocalPcRoomView View(int tier,string? text,int character,DateTimeOffset now)
    {
        var state=Read(text);string day=Day(now);
        return new(tier,tier is 1 or 2&&(string?)state["LoginRewardDay"]!=day,tier==1&&!Rented(state,day,character));
    }
    public static LocalDocumentChange Claim(string? text,int character,bool login,DateTimeOffset now)
    {
        var state=Read(text);string day=Day(now);
        if(login)state["LoginRewardDay"]=day;
        else
        {
            if((string?)state["LegendaryRentalDay"]!=day||state["RentalCharacters"] is not JsonArray)state["RentalCharacters"]=new JsonArray();
            state["LegendaryRentalDay"]=day;
            state["RentalCharacters"]!.AsArray().Add(character);
        }
        return new(true,Domain,text,state.ToJsonString());
    }
}

/// <summary>优享租赁：账号每天只能由一个角色租用，主套装和增益套装各一套，可以换租。</summary>
public sealed record LocalPrivilegeRental(string Day,int Character,int Main=-1,int Buff=-1)
{
    public const string Domain="s9a1_privilege_rental";
}

/// <summary>租赁装备每天 6 点到期，不能分解。换租时收回背包里的原租赁装备。</summary>
public static class LocalRentalRules
{
    public static long Deadline(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        return (reset<=local?reset.AddDays(1):reset).ToUnixTimeSeconds();
    }
    public static LocalAssetsSnapshot Rent(LocalAccountSnapshot account,LocalAssetsSnapshot assets,ImmutableArray<LocalRentalPiece> pieces,
        IEnumerable<LocalRentalPiece> previous,ILocalItemTemplates templates,DateTimeOffset now)
    {
        long end=Deadline(now);
        var returned=previous.Select(p=>p.Item).ToHashSet();
        bool Mine(LocalItemAsset row)=>returned.Contains(row.Template.TemplateId)&&row.Attributes.DisjointRestricted&&row.Attributes.ExpiresAt==end;
        if(assets.Worn.Any(Mine))throw LocalUseItemRules.Refuse("请先脱下正在穿戴的租赁装备，再更换租赁。");
        return LocalAssetMutations.PlanChange(account,assets,[..LocalItemRules.All(assets).Where(r=>r.Location==0&&Mine(r)).Select(r=>new LocalAssetDebit(r.InstanceId,1,r))],
        [
            ..pieces.Select(piece=>
            {
                var template=templates.Get(piece.Item)??throw new InvalidDataException("租赁装备资源缺失。");
                var grant=LocalGiftBoxRules.Grant(template with {PvfGiftItem=true,DailyDeletion=true},1,now);
                var raw=grant.Raw119.ToArray();
                raw[10]=piece.Upgrade;raw[0x57]=piece.Forge;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),piece.Card);
                return grant with {Raw119=[..raw],Attributes=grant.Attributes with
                    {Reinforcement=piece.Upgrade,Forge=piece.Forge,Enchantment=piece.Card,DisjointRestricted=true}};
            })
        ],new());
    }
}

public sealed class LocalRentalExecutor(ILocalRentalStore store,ILocalRentalCatalog catalog,ILocalItemTemplates templates,
    ICommandExecutor inner,TimeProvider? time=null):ICommandExecutor
{
    private readonly TimeProvider _time=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRentalCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        LocalPcRoomView? room=null;
        CommandEffect Fail(string? reason,bool claimed=false)=>new("LocalRental",new LocalRentalOutcome(request.Kind,room,reason,claimed));
        try
        {
            var now=_time.GetUtcNow();
            string? record=await store.ReadDocumentAsync(account,true,LocalPcRoomRules.Domain,token);
            int tier=await store.ReadPcRoomTierAsync(token);
            room=LocalPcRoomRules.View(tier,record,character.Id,now);
            if(request.Kind==LocalRentalKind.View)return Fail(null);
            if(!LocalFatigueItemRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Fail("请回到城镇后再领取。");
            var assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsSnapshot planned;
            LocalDocumentChange[] documents=[];
            ImmutableArray<LocalRentalPiece> pieces=[];
            switch(request.Kind)
            {
                case LocalRentalKind.LoginBox or LocalRentalKind.EpicBox:
                    bool login=request.Kind==LocalRentalKind.LoginBox;
                    if(login?!room.Rewards:!room.Epic)return Fail(login?"需要史诗或传说网吧特权。":"需要史诗网吧特权。");
                    if(login?!room.LoginReady:!room.BoxReady)return Fail("今天已经领取过了。",true);
                    var box=templates.Get(!login?LocalPcRoomRules.EpicEquipmentBox:room.Epic?LocalPcRoomRules.EpicLoginBox:LocalPcRoomRules.LegendaryLoginBox)
                        ??throw new InvalidDataException("网吧礼盒资源缺失。");
                    planned=LocalAssetMutations.PlanChange(account,assets,[],[LocalGiftBoxRules.Grant(box,1,now)],new());
                    documents=[LocalPcRoomRules.Claim(record,character.Id,login,now)];
                    break;
                case LocalRentalKind.Weapon:
                    if(!room.Rewards)return Fail("需要史诗或传说网吧特权。");
                    var weapons=catalog.Weapons(character.Job);
                    if(request.Choice>=weapons.Length)return Fail("请选择本职业的一把武器。");
                    pieces=[weapons[request.Choice]];
                    planned=LocalRentalRules.Rent(account,assets,pieces,weapons,templates,now);
                    break;
                default:
                    if(!assets.Premium.Privilege.Active(now))return Fail("需要先开通优享礼遇。");
                    pieces=catalog.Privilege(character.Job,request.Choice,request.Buff);
                    if(pieces.IsEmpty||request.Job!=character.Job)return Fail("请选择本职业的租赁套装。");
                    string? saved=await store.ReadDocumentAsync(account,true,LocalPrivilegeRental.Domain,token);
                    string day=LocalPcRoomRules.Day(now);
                    var rental=saved is null?null:JsonSerializer.Deserialize<LocalPrivilegeRental>(saved);
                    if(rental?.Day!=day)rental=new(day,character.Id);
                    if(rental.Character!=character.Id)return Fail("今天已由账号内其他角色租赁，6 点后可以重新选择。");
                    int before=request.Buff?rental.Buff:rental.Main;
                    if(before==request.Choice)return Fail("今天已经租用了这套装备。");
                    planned=LocalRentalRules.Rent(account,assets,pieces,
                        before<0?[]:catalog.Privilege(character.Job,(byte)before,request.Buff),templates,now);
                    documents=[new(true,LocalPrivilegeRental.Domain,saved,JsonSerializer.Serialize(
                        request.Buff?rental with {Buff=request.Choice}:rental with {Main=request.Choice}))];
                    break;
            }
            var next=character with {Revision=checked(character.Revision+1)};
            var write=await store.PrepareTagItemAsync(account,assets,new(next,planned,[..documents]),token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);
                var old=LocalItemRules.All(assets).Select(r=>r.InstanceId).ToHashSet();
                var added=LocalItemRules.All(write.ProposedAssets).Where(r=>!old.Contains(r.InstanceId)).ToArray();
                var saved=new LocalRentalOutcome(request.Kind,documents is [{Domain:LocalPcRoomRules.Domain} change]
                        ?LocalPcRoomRules.View(tier,change.After,character.Id,now):room,
                    Account:write.ProposedAccount,Assets:write.ProposedAssets,
                    Slots:[..pieces.Select(p=>added.Single(r=>r.Template.TemplateId==p.Item).Slot)]);
                return new("LocalRental",Prepared:new LocalDungeonPreparedEffect(write,new("LocalRental",saved),Fail(null)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Fail(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Fail(ex.Phase);}
    }
}
