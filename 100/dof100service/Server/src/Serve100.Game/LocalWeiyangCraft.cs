using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

// 47 and 48 use native 153-byte instances, not ordinary bag templates.
public sealed record LocalWeiyangRow(byte List,ushort Slot,uint Template,string Identity,ImmutableArray<byte> Core,
    string Origin,bool Locked=false,long Expires=0,bool TradeConsumed=false)
{
    public bool Valid=>Core.Length==153&&Template is >0 and <uint.MaxValue&&!string.IsNullOrWhiteSpace(Identity)
        &&BinaryPrimitives.ReadUInt16LittleEndian(Core.AsSpan())==Slot
        &&BinaryPrimitives.ReadUInt32LittleEndian(Core.AsSpan(2,4))==Template
        &&(List==47?Slot<=208:List==48&&Slot<100);
    public bool Same(LocalWeiyangRow other)=>this with {Core=other.Core}==other&&Core.AsSpan().SequenceEqual(other.Core.AsSpan());
    public LocalWeiyangRow Move(ushort slot)
    {
        if(List==48?slot>=100:!LocalWeiyangOdd.ValidSlot(Template,slot))throw new InvalidDataException("Wrong Weiyang equipment slot");
        var bytes=Core.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes,slot);
        if(List==47&&slot>=200)bytes[13]=0; // equipping breaks the seal
        return this with {Slot=slot,Core=bytes.ToImmutableArray()};
    }
}
/// <summary>会话里的佩戴玉石快照，只用于角色投影；写入始终以存档行为准。</summary>
public sealed record LocalWeiyangWorn(Guid Owner,long Epoch,ushort Character,ImmutableArray<LocalWeiyangRow> Rows):IModuleState
{
    public bool Current(LocalAccountSnapshot account)=>account.OwnerGuid==Owner&&account.Epoch==Epoch&&account.Selected?.Id==Character;
    public static LocalWeiyangWorn From(LocalAccountSnapshot account,IEnumerable<LocalWeiyangRow> rows)
        =>new(account.OwnerGuid,account.Epoch,account.Selected!.Id,rows.Where(x=>x is {List:47,Slot:>=200}).OrderBy(x=>x.Slot).ToImmutableArray());
}
public sealed record LocalWeiyangChange(ImmutableArray<LocalWeiyangRow> Remove,ImmutableArray<LocalWeiyangRow> Put);
public interface ILocalWeiyangCraftStore
{
    Task<(ImmutableArray<LocalWeiyangRow> Rows,LocalAssetsSnapshot? Assets)> ReadWeiyangRowsAsync(
        LocalAccountSnapshot account,bool assets,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalWeiyangChange change,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangSettlementAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,CancellationToken token);
}

public sealed record LocalWeiyangCraftCommand(ushort Opcode,ImmutableArray<(ushort Slot,uint Template)> Items,
    ushort? MaterialSlot=null,byte Mode=0,byte List=47):SessionCommand;
public sealed record LocalWeiyangCraftOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,
    LocalWeiyangChange? Change=null,ImmutableArray<LocalAssetGrantResult> Grants=default):IModuleOutcome
{
    /// <summary>这次入场已经结算完，不用再查。</summary>
    public LocalWeiyangSettled? Settled {get;init;}
    public LocalWeiyangWorn? Worn {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?Worn is null?[Account,Assets]:[Account,Assets,Worn]:Settled is not null?[Settled]:[];
}

public sealed partial class LocalWeiyangCraftExecutor(ILocalWeiyangCraftStore store,ILocalItemTemplates items,ICommandExecutor inner,
    Func<LocalWeiyangRules?>? rules=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalWeiyangReturnCommand)return await ReturnAsync(context,token);
        if(command is not LocalWeiyangCraftCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Fail(string reason)=>new("LocalWeiyangCraft",new LocalWeiyangCraftOutcome(reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Level:100,Gameplay.Initialized:true} character}
            ||!LocalEntryRules.Owns(account,context.SessionId)||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            // 普通未央的怀隐也提供分解。司南等打造仍只在未央频道办理。
            ||request.Opcode!=19&&character.Town!=126&&!(request.Opcode==26&&character.Town==125))
            return Fail("Scene");
        try
        {
            var (rows,before)=await store.ReadWeiyangRowsAsync(account,true,token);
            if(before is null)return Fail("Inventory");
            var (change,next)=Plan(account,before,rows,request,items,rules?.Invoke()?.Data);
            var write=await store.PrepareWeiyangChangeAsync(account,before,next,change,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,next);
                var outcome=new LocalWeiyangCraftOutcome("Applied",write.ProposedAccount,write.ProposedAssets,change,
                    LocalAssetMutations.Granted(before,write.ProposedAssets))
                {
                    // 只有 C19 能动佩戴槽，其余操作只接受包里的玉石。
                    Worn=request is {Opcode:19,List:47}
                        ?LocalWeiyangWorn.From(write.ProposedAccount,rows.Except(change.Remove).Concat(change.Put)):null
                };
                return new("LocalWeiyangCraft",Prepared:new Prepared(write,outcome,Fail("Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException){return Fail("Persistence");}
        catch(LocalEntryLeaseException){return Fail("Lease");}
        catch(InvalidDataException error) when(request.Opcode==26&&error.Data[LocalAssetMutations.FullBagKey] is string)
        {return Fail("FullBag");}
        catch(InvalidDataException){return Fail("Invalid");}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalWeiyangCraftOutcome outcome,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalWeiyangCraft",outcome);
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }

    public static (LocalWeiyangChange Change,LocalAssetsSnapshot Next) Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalWeiyangRow> rows,LocalWeiyangCraftCommand request,ILocalItemTemplates items,LocalWeiyangData? data=null)
    {
        var keys=request.Items;
        static InvalidDataException Invalid()=>new("Invalid Weiyang craft operands");
        if(keys.IsDefaultOrEmpty||keys.Select(x=>x.Slot).Distinct().Count()!=keys.Length||request.Mode>1)throw Invalid();
        var removed=new List<LocalWeiyangRow>();
        var put=new List<LocalWeiyangRow>();
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        long gold=0;
        LocalWeiyangRow Take(byte list,ushort slot,uint template)
        {
            var row=rows.SingleOrDefault(x=>x.List==list&&x.Slot==slot);
            if(row is null||!row.Valid||row.Locked||row.Expires!=0||row.Template!=template
                ||list==47&&request.Opcode!=19&&slot>=200)throw Invalid();
            removed.Add(row);
            return row;
        }
        void Pay(uint material,uint count)
        {
            var stack=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.MaterialSlot);
            if(stack is null||stack.Template.TemplateId!=material||stack.Template.Kind!=LocalItemKind.Stackable||count==0)throw Invalid();
            debits.Add(new(stack.InstanceId,count,stack));
        }
        var first=keys[0];
        switch(request.Opcode)
        {
            case 19 when keys.Length==2:
                for(int i=0;i<2;i++)
                {
                    var key=keys[i];
                    if(request.List is not (47 or 48)||key.Slot>(request.List==48?99:208)
                        ||key.Template==0&&rows.Any(x=>x.List==request.List&&x.Slot==key.Slot))throw Invalid();
                    if(key.Template!=0)put.Add(Take(request.List,key.Slot,key.Template).Move(keys[1-i].Slot));
                }
                if(put.Count==0)throw Invalid();
                break;
            case 26 when keys.Length<=56:
                foreach(var key in keys)
                {
                    var row=rows.SingleOrDefault(x=>x.List==47&&x.Slot==key.Slot)??throw Invalid();
                    Take(47,row.Slot,row.Template);
                }
                foreach(var group in removed.Select(x=>LocalWeiyangOdd.Disjoint(x.Template)).GroupBy(x=>x.Material))
                {
                    var material=items.Get(group.Key)??throw Invalid();
                    grants.Add(new(material,checked((uint)group.Sum(x=>(long)x.Count)),new(0,0)));
                }
                break;
            case 1783 when keys.Length==2:
            {
                var a=Take(47,first.Slot,first.Template);
                var b=Take(47,keys[1].Slot,keys[1].Template);
                var result=LocalWeiyangOdd.Compound(a.Core.ToArray(),b.Core.ToArray(),request.Mode);
                Pay(result.Material,result.Count);gold=result.Gold;
                uint template=BinaryPrimitives.ReadUInt32LittleEndian(result.Core.AsSpan(2));
                put.Add(new(47,a.Slot,template,Guid.NewGuid().ToString("N"),result.Core.ToImmutableArray(),"compound"));
                break;
            }
            case 1784 when keys.Length==1:
            {
                var source=Take(47,first.Slot,first.Template);
                var sealedItem=LocalWeiyangOdd.Seal(source.Core.ToArray());
                Pay(sealedItem.Material,sealedItem.Count);
                put.Add(source with {Core=sealedItem.Core.ToImmutableArray()});
                break;
            }
            case 1822 when keys.Length==4:
            {
                LocalWeiyangTicket? kind=null;
                foreach(var key in keys.OrderBy(k=>k.Slot))
                {
                    var row=Take(48,key.Slot,key.Template);
                    if(LocalWeiyangTicket.Find(row.Template) is not {Bound:true} info||!new LocalWeiyangCompass(row.Slot,row.Template,row.Identity,row.Core).Usable
                        ||kind is {} prior&&(prior.Floor,prior.Kind)!=(info.Floor,info.Kind))throw Invalid();
                    kind=info;
                }
                if(data is null)throw Invalid();
                // [compass trade type fusion]：90% 同阶，9% 高一阶，1% 高两阶；结果是可交易票。
                int up=RandomNumberGenerator.GetInt32(100) switch {<90=>0,<99=>1,_=>2};
                int floor=Math.Min(LocalWeiyangTicket.Floors,kind!.Value.Floor+up);
                var choices=LocalWeiyangTicket.Same(floor,kind.Value.Party?LocalWeiyangTicketKind.Party:LocalWeiyangTicketKind.Solo);
                uint made=choices[RandomNumberGenerator.GetInt32(choices.Length)];
                // The native update removes four tickets and puts one in the first free slot.
                var slot=(ushort)Enumerable.Range(0,100).First(n=>rows.All(x=>x.List!=48||x.Slot!=n)||keys.Any(k=>k.Slot==n));
                var ticket=LocalWeiyangCompass.Create(made,slot,Guid.NewGuid(),data.CreateCompass(made,Random.Shared));
                put.Add(new(48,slot,ticket.Template,ticket.Identity,ticket.Core.SetItem(10,32),"exchange"));
                break;
            }
            case 1823 when keys.Length==1&&request.MaterialSlot is {} sacrifice:
            {
                var source=Take(48,first.Slot,first.Template);
                var jade=rows.SingleOrDefault(x=>x.List==47&&x.Slot==sacrifice)??throw Invalid();
                var ticket=new LocalWeiyangCompass(source.Slot,source.Template,source.Identity,source.Core);
                if(data is null||!ticket.Usable||ticket.Info is {Broken:true} or {Special:true}||!LocalWeiyangOdd.Complete(jade.Core.ToArray()))throw Invalid();
                Take(47,sacrifice,jade.Template);
                var info=ticket.Info;
                var core=source.Core.ToArray();
                if(LocalWeiyangOdd.Real(jade.Template))
                {
                    // [compass real odd fusion info]：品级越高越容易换出额外掉落词条，否则换成同阶的普通词条。
                    int at=128+RandomNumberGenerator.GetInt32(info.OptionCount);
                    bool bonus=RandomNumberGenerator.GetInt32(100)<LocalWeiyangOdd.Rank(jade.Template) switch {1=>15,2=>35,3=>60,_=>80};
                    if(bonus)
                    {
                        byte[] extra=info.Party?[173,174,177,178]:[173,174,175,176];
                        var free=extra.Where(id=>id!=core[at]).ToArray();
                        core[at]=free[RandomNumberGenerator.GetInt32(free.Length)];
                    }
                    else
                    {
                        // 普通词条按组互斥，换掉的那条自己也不会原样抽回来。
                        var used=core.AsSpan(128,info.OptionCount).ToArray();
                        var groups=data.Floor(info.Floor).Compass.Where(g=>!g.Options.Any(o=>used.Contains(o.Id))).ToArray();
                        if(groups.Length==0)throw Invalid();
                        core[at]=LocalWeiyangData.Pick(Random.Shared,groups[LocalWeiyangData.Draw(Random.Shared,groups.Select(g=>g.Weight).ToArray())]);
                    }
                }
                else
                {
                    // 玉荣把魔化值灌进司南，每满一档多一只普通怪，封顶后不再接受。
                    var (_,follower,power)=ticket.Population;
                    if(power>=info.PowerLimit)throw Invalid();
                    int next=Math.Min(info.PowerLimit,power+LocalWeiyangOdd.Power(jade.Core.ToArray()));
                    LocalWeiyangCompassCore.WritePopulation(core,(byte)(info.BaseCount.Common+next/info.PowerStep),follower,next);
                }
                put.Add(source with {Core=core.ToImmutableArray()});
                break;
            }
            default:throw Invalid();
        }
        if(put.Any(x=>!x.Valid))throw Invalid();
        var planned=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),new(-gold),preferQuickSlots:false);
        return(new(removed.ToImmutableArray(),put.ToImmutableArray()),planned);
    }
}
