using System.Collections.Immutable;
using static Serve100.Game.LocalElfFestival;

namespace Serve100.Game;

public interface ILocalElfFestivalStore
{
    Task<string?> ReadElfFestivalAsync(LocalAccountSnapshot account,CancellationToken token);
    Task SaveElfFestivalAsync(LocalAccountSnapshot account,string? previous,string state,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareElfFestivalAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter actor,LocalAssetsSnapshot after,string? previous,string state,CancellationToken token);
}
public sealed record LocalElfCommand(ushort Opcode,ushort Sequence,byte[] Body,bool Town,bool Forest,Guid Instance=default,
    Func<LocalCharacter,int,bool>? CanProject=null):SessionCommand;
public sealed record LocalElfSession(ushort Actor,long Epoch,long Selection,Guid Play,
    ImmutableArray<(ushort Opcode,ushort Sequence)> Recent,int BattleSet=0,long Until=0):IModuleState;
public sealed record LocalElfOutcome(LocalElfChange? Change=null,LocalElfSession? View=null,LocalAccountSnapshot? Account=null,
    LocalAssetsSnapshot? Assets=null,ushort Slot=0,string? Error=null):IModuleOutcome
{
    public string Status=>Change==null?"Rejected":"Applied";
    public ImmutableArray<IModuleState> StateChanges=>View==null?[]:Account==null?[View]:[View,Account,Assets!];
}
public sealed class LocalElfFestivalExecutor(ILocalElfFestivalStore store,Func<uint,LocalItemTemplate?> items,
    ICommandExecutor inner,TimeProvider? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalElfForestCommand forest)
            return await new LocalElfForestExecutor(store,items,clock??TimeProvider.System).ExecuteAsync(forest,context,token);
        if(command is not LocalElfCommand r)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Reject(string message)=>new("ElfFestival",new LocalElfOutcome(Error:message));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}||!LocalEntryRules.Owns(account,context.SessionId)
            ||channel is {Kind:not LocalChannelKind.Town}||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject("请在普通城镇参加活动。");
        long generation=channel?.SelectionGeneration??0;
        var previous=context.Snapshot.Get<LocalElfSession>();
        if(previous?.Actor!=actor.Id||previous.Epoch!=account.Epoch||previous.Selection!=generation)previous=null;
        var recent=previous?.Recent??[];
        if(r.Opcode!=0&&recent.Contains((r.Opcode,r.Sequence)))return Reject("重复操作。");
        try
        {
            var now=(clock??TimeProvider.System).GetUtcNow();
            var active=LocalElfEvents.At(now.ToUnixTimeSeconds());
            active=active with {Song=active.Song&&r.Town,Jewels=active.Jewels&&r.Town,Forest=active.Forest&&r.Forest};
            bool Near(int x,int y)=>r.Town&&actor is {Town:156,Area:0}&&Math.Abs(actor.X-x)<=180&&Math.Abs(actor.Y-y)<=100;
            var raw=await store.ReadElfFestivalAsync(account,token);
            bool bhan=actor is {Town:38,Area:1}&&Math.Abs(actor.X-118)<=180&&Math.Abs(actor.Y-226)<=100;
            var change=Plan(raw,new(r.Opcode,r.Sequence,r.Body,actor.Id,Near(594,237),Near(285,268),previous?.Play??default,bhan),
                now,active,(set,_)=>r.CanProject?.Invoke(actor,set)==true);
            if(r.Opcode!=0)
            {
                if(recent.Length==64)recent=recent.RemoveAt(0);
                recent=recent.Add((r.Opcode,r.Sequence));
            }
            var ring=active.Jewels&&r.CanProject!=null?BattleSet(change.State,now.ToUnixTimeSeconds()):default;
            var view=new LocalElfSession(actor.Id,account.Epoch,generation,change.Play,recent,ring.Set,ring.Until);
            if(change.Costs.Count==0&&change.Mail.Count==0)
            {
                if(raw!=change.State)await store.SaveElfFestivalAsync(account,raw,change.State,token);
                return new("ElfFestival",new LocalElfOutcome(change,view));
            }
            if(context.Snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account))return Reject("请等背包加载完成。");
            var costs=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            foreach(var (item,count) in change.Costs)
            {
                if(r.Opcode is 44 or 507)
                {
                    var source=LocalUseItemRules.Source(assets,BitConverter.ToUInt16(r.Body),item,now.ToUnixTimeMilliseconds());
                    if(source.InstanceId!=r.Instance)return Reject("道具栏位已变化。");
                    costs.Add(new(source.InstanceId,1,source));
                    continue;
                }
                int left=count;
                foreach(var row in assets.Items.Where(x=>x.Template.TemplateId==item&&LocalItemRules.OrdinaryNew(x)
                    &&!(x.Attributes.ExpiresAt<=now.ToUnixTimeSeconds())&&(LocalItemQuickSlots.OpenInventory(x,assets)
                        ||x.Location==LocalItemRules.CommonInventoryLocation)).OrderByDescending(x=>x.Location).ThenBy(x=>x.Slot))
                {
                    uint used=Math.Min((uint)left,row.Count);
                    costs.Add(new(row.InstanceId,used,row));
                    left-=(int)used;
                    if(left==0)break;
                }
                if(left>0)return Reject("活动材料不足。");
            }
            LocalAssetGrant Grant(uint item,uint count)=>LocalGiftBoxRules.Grant(items(item)
                ??throw new InvalidDataException("活动道具模板缺失。"),count,now);
            string key=$"elf:{account.OwnerGuid:N}:{account.Epoch}:{actor.Id}:{r.Opcode}:{r.Sequence}:{assets.Revision}";
            var mailbox=actor.Gameplay.Mailbox;
            int index=0;
            foreach(var (item,count) in change.Mail)
            {
                var delivery=LocalMailboxRules.DeliverSideEvent(actor.Id,mailbox,$"{key}:{index++}",
                    new("伽拉德","精灵传说","请查收精灵活动奖励。",0,[Grant(item,(uint)count)]),now);
                if(!delivery.Created)return Reject("活动奖励已投递。");
                mailbox=delivery.Next;
            }
            actor=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            ImmutableArray<LocalAssetGrant> grants=change.Purchase==0?[]:[Grant(change.Purchase,BitConverter.ToUInt32(r.Body,4))];
            var next=LocalAssetMutations.PlanChange(account,assets,costs.ToImmutable(),grants,new(),
                new(key,Convert.ToHexString(r.Body),"elf"),actor,preferQuickSlots:false);
            ushort slot=change.Purchase==0?(ushort)0:next.Items.First(x=>x.Template.TemplateId==change.Purchase
                &&x.Count>(assets.Items.SingleOrDefault(y=>y.InstanceId==x.InstanceId)?.Count??0)).Slot;
            var write=await store.PrepareElfFestivalAsync(account,assets,actor,next,raw,change.State,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,actor,next,write.ProposedAccount,write.ProposedAssets);
                var result=new LocalElfOutcome(change,view,write.ProposedAccount,write.ProposedAssets,slot);
                return new("ElfFestival",Prepared:new LocalDungeonPreparedEffect(write,new("ElfFestival",result),Reject("精灵活动保存失败。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException e){return Reject(e.Message);}
        catch(Exception e) when(e is LocalEntryLeaseException or LocalEntryPersistenceException){return Reject("请重新打开精灵活动。");}
    }
}
