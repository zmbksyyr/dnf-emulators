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
        if(!LocalWeiyangOdd.ValidSlot(Template,slot))throw new InvalidDataException("Wrong Weiyang equipment slot");
        var bytes=Core.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes,slot);
        if(slot>=200)bytes[13]=0; // equipping breaks the seal
        return this with {Slot=slot,Core=bytes.ToImmutableArray()};
    }
}
public sealed record LocalWeiyangChange(ImmutableArray<LocalWeiyangRow> Remove,ImmutableArray<LocalWeiyangRow> Put);
public interface ILocalWeiyangCraftStore
{
    Task<(ImmutableArray<LocalWeiyangRow> Rows,LocalAssetsSnapshot? Assets)> ReadWeiyangRowsAsync(
        LocalAccountSnapshot account,bool assets,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalWeiyangChange change,CancellationToken token);
}

public sealed record LocalWeiyangCraftCommand(ushort Opcode,ImmutableArray<(ushort Slot,uint Template)> Items,
    ushort? MaterialSlot=null,byte Mode=0):SessionCommand;
public sealed record LocalWeiyangCraftOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,
    LocalWeiyangChange? Change=null,ImmutableArray<LocalAssetGrantResult> Grants=default):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?[Account,Assets]:[];
}

public sealed class LocalWeiyangCraftExecutor(ILocalWeiyangCraftStore store,ILocalItemTemplates items,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWeiyangCraftCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Fail(string reason)=>new("LocalWeiyangCraft",new LocalWeiyangCraftOutcome(reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Level:100,Gameplay.Initialized:true} character}
            ||!LocalEntryRules.Owns(account,context.SessionId)||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||request.Opcode!=19&&character.Town!=126)return Fail("Scene");
        try
        {
            var (rows,before)=await store.ReadWeiyangRowsAsync(account,true,token);
            if(before is null)return Fail("Inventory");
            var (change,next)=Plan(account,before,rows,request,items);
            var write=await store.PrepareWeiyangChangeAsync(account,before,next,change,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,next);
                var outcome=new LocalWeiyangCraftOutcome("Applied",write.ProposedAccount,write.ProposedAssets,change,
                    LocalAssetMutations.Granted(before,write.ProposedAssets));
                return new("LocalWeiyangCraft",Prepared:new Prepared(write,outcome,Fail("Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException){return Fail("Persistence");}
        catch(LocalEntryLeaseException){return Fail("Lease");}
        catch(InvalidDataException){return Fail("Invalid");}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalWeiyangCraftOutcome outcome,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalWeiyangCraft",outcome);
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }

    public static (LocalWeiyangChange Change,LocalAssetsSnapshot Next) Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalWeiyangRow> rows,LocalWeiyangCraftCommand request,ILocalItemTemplates items)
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
                    if(key.Slot>208||key.Template==0&&rows.Any(x=>x.List==47&&x.Slot==key.Slot))throw Invalid();
                    if(key.Template!=0)put.Add(Take(47,key.Slot,key.Template).Move(keys[1-i].Slot));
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
                foreach(var key in keys.OrderBy(k=>k.Slot))
                {
                    var row=Take(48,key.Slot,key.Template);
                    if(!LocalWeiyangCompass.IsBoundFirstFloor(row.Template)||!new LocalWeiyangCompass(row.Slot,row.Template,row.Identity,row.Core).Usable)throw Invalid();
                }
                // The native update removes four tickets and puts one in the first free slot.
                var slot=(ushort)Enumerable.Range(0,100).First(n=>rows.All(x=>x.List!=48||x.Slot!=n)||keys.Any(k=>k.Slot==n));
                var ticket=LocalWeiyangCompass.Create(LocalWeiyangCompass.FirstFloor,slot,Guid.NewGuid());
                put.Add(new(48,slot,ticket.Template,ticket.Identity,ticket.Core.SetItem(10,32),"exchange"));
                break;
            }
            case 1823 when keys.Length==1&&request.MaterialSlot is {} sacrifice:
            {
                var source=Take(48,first.Slot,first.Template);
                var jade=rows.SingleOrDefault(x=>x.List==47&&x.Slot==sacrifice)??throw Invalid();
                if(!LocalWeiyangOdd.Real(jade.Template)
                    ||!new LocalWeiyangCompass(source.Slot,source.Template,source.Identity,source.Core).Usable)throw Invalid();
                Take(47,sacrifice,jade.Template);
                // First/second floor solo tickets have two options. PvF: single additional options 173..176.
                var core=source.Core;
                if(core[128]==0||core[129]==0||core.AsSpan(130,14).IndexOfAnyExcept((byte)0)>=0)throw Invalid();
                int at=128+RandomNumberGenerator.GetInt32(2);
                int rate=jade.Template switch {400410171=>15,400410172=>35,400410173=>60,400410174=>80,_=>throw Invalid()};
                bool bonus=RandomNumberGenerator.GetInt32(100)<rate;
                byte option;
                do option=(byte)(bonus?RandomNumberGenerator.GetInt32(173,177):RandomNumberGenerator.GetInt32(1,173));
                while(option==core[128]||option==core[129]);
                put.Add(source with {Core=core.SetItem(at,option)});
                break;
            }
            default:throw Invalid();
        }
        if(put.Any(x=>!x.Valid))throw Invalid();
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),new(-gold),preferQuickSlots:false);
        return(new(removed.ToImmutableArray(),put.ToImmutableArray()),next);
    }
}
