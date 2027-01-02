using System.Collections.Immutable;
using System.Security.Cryptography;
using static Serve100.Game.LocalDanjinTables;

namespace Serve100.Game;

public static partial class LocalMailboxRules
{
    internal static LocalMailboxState Danjin(ushort actor,LocalMailboxState mailbox,string key,string title,LocalAssetGrant grant,DateTimeOffset now)
    {
        var delivery=DeliverCore(actor,mailbox,key,new("土罐",title,title+"奖励已送达，请查收。",0,[grant]),
            checked((uint)now.ToUnixTimeSeconds()),false,true);
        if(!delivery.Created)throw new InvalidDataException("Danjin award already delivered");
        return delivery.Next;
    }
}

public sealed class LocalDanjinExecutor(ILocalDanjinStore store,ILocalItemTemplates items,ICommandExecutor inner,
    TimeProvider? clock=null,Func<int,int>? draw=null):ICommandExecutor
{
    public const uint Notebook=490711013,Key=490711014,JarItem=490711015;
    public static string ReceiptKey(LocalAccountSnapshot account,LocalDanjinCommand req)
        =>$"event:{req.Event}:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{req.Opcode}:{req.Sequence}";
    private readonly TimeProvider time=clock??TimeProvider.System;
    private T Roll<T>(T[] rows,Func<T,int> weight)
    {
        int ticket=(draw??RandomNumberGenerator.GetInt32)(rows.Sum(weight));
        return rows.First(x=>(ticket-=weight(x))<0);
    }
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDanjinCommand req)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason,string status="Rejected")=>new("Danjin",new LocalDanjinOutcome(status,account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("角色已离线。","LeaseLost");
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}
            ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle} run&&run.Current(account))
            return Reject("请回普通城镇参加活动。");
        var now=time.GetUtcNow();
        bool Active(ushort id)=>LocalFestivalCalendar.Active(id,now.ToUnixTimeSeconds());
        if(req.Opcode==0?!Active(389)&&!Active(615):!Active(req.Event==312?(ushort)389:req.Event))
            return Reject("土罐活动尚未开启。");
        try
        {
            var (raw,state)=await store.ReadDanjinAsync(account,token);
            var previous=context.Snapshot.Get<LocalDanjinView>();
            if(previous?.Owner!=account.OwnerGuid||previous.Epoch!=account.Epoch||previous.Actor!=actor.Id||previous.Day!=state.Day)
                previous=null;
            LocalDanjinView View(bool picked=false)=>new(account.OwnerGuid,account.Epoch,actor.Id,state.Day,state.Paid,state.FreeDay,
                [..state.Taken],picked?req.Slot:previous?.LastJar??-1,picked?time.GetTimestamp():previous?.LastTick??0);
            if(req.Opcode==0||req is {Opcode:681,Event:312 or 389 or 615})
                return new("Danjin",new LocalDanjinOutcome("View",account,state,View()));
            if(req.Opcode==680&&previous==null)
                return new("Danjin",new LocalDanjinOutcome("Refresh",account,state,View(),Reason:"请按刷新后的列表重新选择。"));
            var before=await store.ReadAssetsAsync(account,token);
            string key=ReceiptKey(account,req);
            if(before.Receipts.ContainsKey(key))return Reject("本次操作已经处理。","Replay");
            var costs=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
            var mail=new List<(uint Id,int Count)>();
            var draws=new List<LocalDanjinDraw>();
            uint prize=0;
            int quantity=0;
            int[] tiers=[];
            var title="阿拉德流浪之旅";
            LocalAssetGrant Grant(uint id,int n)=>LocalGiftBoxRules.Grant(items.Get(id)??throw LocalUseItemRules.Refuse(
                $"活动道具 {id} 未加载，请检查配套资源。"),checked((uint)n),now);
            void Debit(uint id,int count,int? slot=null)
            {
                var rows=before.Items.Where(x=>x.Template.TemplateId==id&&LocalItemRules.OrdinaryNew(x)
                    &&!(x.Attributes.ExpiresAt<=now.ToUnixTimeSeconds())
                    &&(LocalItemQuickSlots.OpenInventory(x,before)||id==Coin&&x.Location==LocalItemRules.CommonInventoryLocation))
                    .OrderByDescending(x=>x.Location).ThenBy(x=>x.Slot).ToArray();
                // 仅十连开罐可从选中格起跨堆叠补足。C160 的笔记本必须来自指定格，钥匙可从多个格扣除。
                if(slot!=null&&!rows.Any(x=>x.Slot==slot&&(x.Count>=count||id==JarItem&&count==10)))
                    throw LocalUseItemRules.Refuse("请重新选择背包里数量足够的土罐道具。");
                foreach(var row in rows.OrderByDescending(x=>x.Slot==slot))
                {
                    uint used=Math.Min(row.Count,(uint)count);
                    costs.Add(new(row.InstanceId,used,row));
                    count-=(int)used;
                    if(count==0)return;
                }
                throw LocalUseItemRules.Refuse(id==Coin?"土罐的特制金币不足。":"请检查土罐材料的数量、期限与道具锁。");
            }
            switch(req.Opcode,req.Event)
            {
                case (680,615) when (uint)req.Slot<Jars.Length:
                {
                    if(previous!.Paid!=state.Paid||previous.FreeDay!=state.FreeDay||
                        previous.LastJar==req.Slot&&time.GetElapsedTime(previous.LastTick)<TimeSpan.FromMilliseconds(1500))
                        return Reject("商店状态已变化，请稍后重新选择。");
                    var jar=Jars[req.Slot];
                    var available=jar.Items.Where((_,i)=>(state.Drawn[req.Slot]&(1u<<i))==0).ToArray();
                    if(available.Length==0)return Reject("该袖珍罐已售罄。");
                    if(jar.Unlimited&&state.FreeDay<state.Day)state.FreeDay=state.Day;
                    else
                    {
                        Debit(Coin,jar.Coins);
                        state.Paid++;
                        tiers=Enumerable.Range(0,Energy.Length).Where(i=>Energy[i].Threshold==state.Paid).ToArray();
                    }
                    var picked=Roll(available,x=>x.Weight);
                    prize=picked.Item;quantity=picked.Count;
                    if(!jar.Unlimited)
                        for(int i=0;i<jar.Items.Length;i++)
                            if(jar.Items[i].Item==prize)state.Drawn[req.Slot]|=1u<<i;
                    title="土罐的特别袖珍罐商店";
                    mail.Add((prize,quantity));
                    foreach(int index in tiers)mail.Add((Energy[index].Item,Energy[index].Count));
                    break;
                }
                case (680,312 or 389):
                    mail=state.Claim(req.Event,req.Slot,previous!);
                    break;
                case (160,2636) when req.Count is >=1 and <=100:
                case (208,2636) when req.Slot!=req.KeySlot&&req.Count==1:
                    quantity=req.Count;
                    Debit(Notebook,quantity,req.Slot);
                    Debit(Key,quantity,req.Opcode==208?req.KeySlot:null);
                    grants.Add(Grant(JarItem,quantity));
                    break;
                case (1956,2636) when req.Count is 1 or 10:
                    Debit(JarItem,req.Count,req.Slot);
                    title="土罐的袖珍罐";
                    for(int i=0;i<req.Count;i++)
                    {
                        var grade=Roll(Lucky,x=>x.Weight);
                        var goods=Roll(Goods,x=>x.Weight);
                        var item=Roll(grade.Items,x=>x.Weight);
                        draws.Add(new((byte)(Array.IndexOf(Lucky,grade)+1),goods.Item,item.Item,goods.Count,item.Count));
                        mail.Add((goods.Item,goods.Count));
                        mail.Add((item.Item,item.Count));
                    }
                    break;
                default:return Reject("请重新选择土罐活动。");
            }
            var mailbox=actor.Gameplay.Mailbox;
            for(int i=0;i<mail.Count;i++)
                mailbox=LocalMailboxRules.Danjin(actor.Id,mailbox,$"{key}:{i}",title,Grant(mail[i].Id,mail[i].Count),now);
            var character=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            var receipt=new LocalRewardReceipt(key,$"{req.Slot}:{req.Count}:{req.KeySlot}",
                req.Opcode is 160 or 208?JarItem.ToString():$"{state.Power}|"+string.Join(',',mail.Select(x=>$"{x.Id}:{x.Count}")));
            var after=LocalAssetsRules.PlanChange(account,before,costs.ToImmutable(),grants.ToImmutable(),new(),receipt,character);
            var write=await store.PrepareDanjinAsync(account,before,character,after,raw,state,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,before,character,after,write.ProposedAccount,write.ProposedAssets);
                var saved=write.ProposedAssets;
                var result=new LocalDanjinOutcome("Changed",write.ProposedAccount,state,View(req.Event==615),saved)
                {
                    Quantity=quantity,Prize=prize,Tiers=tiers,Draws=[..draws],
                    SharedCost=costs.Any(c=>c.Expected?.Location==LocalItemRules.CommonInventoryLocation),
                    Jar=req.Opcode!=208?null:saved.Items.Single(x=>x.Location==0&&x.Template.TemplateId==JarItem
                        &&x.Count>(before.Items.SingleOrDefault(o=>o.InstanceId==x.InstanceId)?.Count??0))
                };
                return new("Danjin",Prepared:new LocalDungeonPreparedEffect(write,new("Danjin",result),Reject("保存失败，未扣材料。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("账号状态已变化，请重新打开活动。");}
        catch(LocalEntryPersistenceException){return Reject("保存失败，未扣材料。");}
        catch(InvalidDataException ex)
        {
            return new("Danjin",new LocalDanjinOutcome("Rejected",account,
                Reason:LocalGiftBoxRules.PlayerMessage(ex)??"请检查配套道具、邮箱和背包空位。"){Detail=ex.Message});
        }
    }
}
