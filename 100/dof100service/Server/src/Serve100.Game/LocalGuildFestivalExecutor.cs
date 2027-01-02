using System.Collections.Immutable;
using static Serve100.Game.LocalGuildFestival;

namespace Serve100.Game;

public sealed record LocalGuildFestivalCommand(ushort Actor,LocalGuildFestivalKey Guild,byte Grade,ushort Opcode,
    ushort Sequence,uint Action=0,ushort Value=0,LocalGuildFestivalMission? Mission=null):SessionCommand;
public sealed record LocalGuildFestivalView(ushort Actor,long Epoch,long Selection,LocalGuildFestivalKey Guild,
    long Until,long NextMinute,ushort Area,ushort Room,ImmutableArray<(ushort Opcode,ushort Sequence)> Recent):IModuleState;
public sealed record LocalGuildFestivalOutcome(LocalGuildFestivalView? View=null,LocalGuildFestivalProgress? Progress=null,
    LocalGuildFestivalHall? Hall=null,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,
    LocalGuildRpsRoom? Round=null,int Rival=0,int Boxes=0,ushort Slot=0,string? Error=null):IModuleOutcome
{
    public string Status=>View==null?"Rejected":"Applied";
    public ImmutableArray<IModuleState> StateChanges=>View==null?[]:Account==null?[View]:[View,Account,Assets!];
}

public sealed class LocalGuildFestivalExecutor(ILocalGuildFestivalStore store,Func<uint,LocalItemTemplate?> items,
    ICommandExecutor inner,TimeProvider? clock=null,Func<int>? rival=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalGuildFestivalCommand r)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Fail(string error)=>new("GuildFestival",new LocalGuildFestivalOutcome(Error:error));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        var now=(clock??TimeProvider.System).GetUtcNow();
        long day=LocalCashPurchaseLimits.DayStart(now),unix=now.ToUnixTimeSeconds(),ms=now.ToUnixTimeMilliseconds();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}||actor.Id!=r.Actor
            ||!LocalEntryRules.Owns(account,context.SessionId)||r.Guild.Guild==0||assets==null||!assets.Current(account)
            ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Fail("请在普通频道的公会大厅参加庆典。");
        bool open=LocalFestivalCalendar.Active(2528,unix);
        if(!open&&r.Opcode!=0)return Fail("公会庆典未开放。");
        var selection=context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
        var previous=context.Snapshot.Get<LocalGuildFestivalView>();
        if(previous?.Actor!=actor.Id||previous.Guild!=r.Guild||previous.Epoch!=account.Epoch||previous.Selection!=selection)previous=null;
        var recent=previous?.Recent??[];
        if(r.Opcode!=0&&recent.Contains((r.Opcode,r.Sequence)))return Fail("重复请求。");
        try
        {
            var hall=await store.ReadGuildFestivalAsync(r.Guild,token);
            var original=hall;
            var progress=actor.Gameplay.GuildFestival is {} current&&current.Day==day?current:new(day);
            if(progress.Mission!=null&&progress.MissionGuild!=r.Guild.Guild)progress=progress with {Mission=null,MissionGuild=0};
            var room=hall.Room;
            if(room!=null&&day-room.Day is not (0 or 86400))room=null;
            bool inHall=Lobby(actor),inside=actor is {Town:8,Area:3};
            bool manager=LocalGuildRules.CanManage(r.Grade);
            long until=open&&hall.DanceUntil>unix?hall.DanceUntil:0;
            long minute=inside&&until>0?previous?.Until==until&&previous.NextMinute>0?previous.NextMinute:ms+60000:0;
            ushort panel=inHall&&room?.Contains(actor.Id)==true?room.Number:(ushort)0;
            LocalGuildFestivalView View()=>new(actor.Id,account.Epoch,selection,r.Guild,until,minute,actor.Area,panel,recent);
            if(r.Opcode==0)return new("GuildFestival",new LocalGuildFestivalOutcome(View(),progress,hall with {Room=room}));
            LocalItemTemplate Template(uint id)=>items(id)??throw new InvalidDataException("公会庆典物品模板缺失。");
            ImmutableArray<LocalAssetGrant> grants=[];
            ImmutableArray<LocalAssetDebit> debits=[];
            int price=0,boxes=0,opponent=0;
            ushort slot=r.Value;
            LocalGuildRpsRoom? round=null;
            LocalRewardReceipt? receipt=null;
            void Consume(uint item)
            {
                var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==r.Value);
                if(source is not {Count:1}||source.Template.TemplateId!=item||source.Attributes.Locked
                    ||!LocalItemQuickSlots.OpenInventory(source,assets)||!LocalItemRules.OrdinaryNew(source)
                    ||source.Attributes.ExpiresAt is {} end&&end<=unix)throw new InvalidDataException("请确认使用券未过期且未锁定。");
                debits=[new(source.InstanceId,1,source)];
            }
            void Reward(string suffix,string title,uint item,int count)
            {
                string key=$"guild-festival:{r.Guild.Guild}:{r.Guild.Created}:{suffix}";
                if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("该轮奖励已领取。");
                (actor,_)=Award(actor,key,title,item,(uint)count,items,now);
                receipt=new(key,$"{item}:{count}","mailed");
            }
            switch(r.Opcode)
            {
                case 21 when inHall:
                    price=r.Action switch {Dance=>500000,Ticket=>50000,Rps=>150000,_=>0};
                    if(price==0||assets.Gold<price)return Fail("请检查商品和金币余额。");
                    if(r.Action==Dance&&!manager)return Fail("只有会长或副会长能购买跳舞券。");
                    if(r.Action==Ticket)
                    {
                        if(r.Mission==null||actor.Level<r.Mission.Level||progress.Bought>=3)return Fail("请检查地下城等级和每日三张限购。");
                        progress=progress with {Bought=progress.Bought+1};
                    }
                    grants=[LocalGiftBoxRules.Grant(Template(r.Action),1,now)];
                    break;
                case 507 when r.Action==257:
                    if(!manager||until>0)return Fail("仅会长或副会长可在未开场时开启跳舞庆典。");
                    Consume(Dance);
                    until=unix+15*60;
                    hall=hall with {DanceUntil=until};
                    break;
                case 507 when r.Action==255:
                    if(r.Mission==null||actor.Level<r.Mission.Level||progress.Mission!=null
                        ||actor.Gameplay.Quests.Active.Count>=20||actor.Gameplay.Quests.Active.ContainsKey(r.Mission.Quest))
                        return Fail("请检查庆典任务等级、已接任务和剩余空位。");
                    Consume(Ticket);
                    progress=progress with {Mission=r.Mission,MissionGuild=r.Guild.Guild};
                    break;
                case 1777 when inside:
                    if(until==0||minute==0||ms<minute||progress.Dances>=5||unix-progress.LastDance<60)
                        return Fail("请在跳舞区域停留一分钟，每天最多领取五次。");
                    progress=progress with {Dances=progress.Dances+1,LastDance=unix};
                    Reward($"dance:{day}:{progress.Dances}","公会庆典 · 参与奖励",DanceBox,1);
                    minute=ms+60000;
                    break;
                case 1776 when inHall:
                    if(r.Action is 2 or 4 or 5 or 6&&(previous?.Area!=actor.Area||previous.Room==0
                        ||previous.Room!=room?.Number||!room.Contains(actor.Id)))return Fail("等候室已变化。");
                    switch(r.Action)
                    {
                        case 1 when room==null&&progress.Plays<DailyGames:
                            Consume(Rps);
                            panel=hall.Number>=32767?(ushort)1:(ushort)(hall.Number+1);
                            room=new(panel,actor.Id,actor.Name,day,[]);
                            hall=hall with {Number=panel};
                            break;
                        case 2 when room?.Owner==actor.Id:
                            round=room;room=null;panel=0;
                            break;
                        case 3 when room is {Started:false}&&r.Value==room.Number&&!room.Contains(actor.Id)&&room.Guests.Length<19:
                            room=room with {Guests=room.Guests.Add(actor.Id)};
                            panel=room.Number;
                            break;
                        case 4 when room!=null&&room.Owner!=actor.Id:
                            room=room with {Guests=room.Guests.Remove(actor.Id)};
                            round=room;panel=0;
                            break;
                        case 5 when room is {Started:false}&&room.Owner==actor.Id&&r.Value==room.Number&&progress.Plays<DailyGames:
                            room=room with {Started=true,ReadyMs=ms+1000,Day=day,Paid=progress.Boxes};
                            progress=progress with {Plays=progress.Plays+1};
                            break;
                        case 6 when room is {Started:true,Turn:<Rounds}&&room.Owner==actor.Id&&ms>=room.ReadyMs&&r.Value<=2:
                            opponent=rival?.Invoke()??Random.Shared.Next(3);
                            room=room with {Turn=room.Turn+1,Wins=room.Wins+(Outcome(r.Value,opponent)==2?1:0),ReadyMs=ms+4000};
                            round=room;
                            if(room.Turn==Rounds)
                            {
                                boxes=Math.Min(room.Wins,DailyBoxes-room.Paid);
                                if(boxes>0)Reward($"rps:{room.Day}:{room.Number}","公会庆典 · 合作石头剪刀布",VictoryBox,boxes);
                                if(room.Day==day)progress=progress with {Boxes=progress.Boxes+boxes};
                                room=null;
                            }
                            break;
                        default:return Fail("请检查等候室、出拳时机和每日场次。");
                    }
                    hall=hall with {Room=room};
                    break;
                default:return Fail("请检查公会庆典操作和所在区域。");
            }
            if(hall!=original)hall=hall with {Revision=checked(original.Revision+1)};
            actor=actor with {Gameplay=actor.Gameplay with {GuildFestival=progress}};
            var next=LocalAssetMutations.PlanChange(account,assets,debits,grants,new(Gold:-price),receipt,actor,preferQuickSlots:false);
            if(r.Opcode==21)slot=LocalItemRules.All(next).Single(x=>x.Template.TemplateId==r.Action&&x.Location==0
                &&x.Count>(LocalItemRules.All(assets).SingleOrDefault(y=>y.InstanceId==x.InstanceId)?.Count??0)).Slot;
            var write=await store.PrepareGuildFestivalAsync(account,assets,actor,next,r.Guild,hall==original?null:hall,token);
            try
            {
                // 只改变等候室或出拳进度时，提交公会文档但不增加角色版本号。
                if(write.ProposedAssets.Revision==assets.Revision)
                    LocalPreparedGameplayProof.Validate(write,account,assets,actor,next);
                else LocalCommerceExecutor.ValidatePrepared(account,assets,actor,next,write.ProposedAccount,write.ProposedAssets);
                if(recent.Length==32)recent=recent.RemoveAt(0);
                recent=recent.Add((r.Opcode,r.Sequence));
                var success=new LocalGuildFestivalOutcome(View(),progress,hall,write.ProposedAccount,write.ProposedAssets,round,opponent,boxes,slot);
                return new("GuildFestival",Prepared:new LocalDungeonPreparedEffect(write,new("GuildFestival",success),Fail("庆典保存失败。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException e){return Fail(e.Message);}
        catch(Exception e) when(e is LocalEntryPersistenceException or LocalEntryLeaseException){return Fail("请重新打开公会庆典。");}
    }
}
