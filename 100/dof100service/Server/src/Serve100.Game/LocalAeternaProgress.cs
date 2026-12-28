using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalAeternaReward(uint Item,uint Count);
public sealed record LocalAeternaProduct(int Line,uint Item,uint Count,int Weight,bool Great);
public sealed record LocalAeternaRecipe(int Id,int Level,int WeeklyLimit,int Seconds,
    ImmutableArray<LocalAeternaReward> Materials,ImmutableArray<LocalAeternaProduct> Products)
{
    public LocalAeternaProduct Roll(int pick)
    {
        foreach(var product in Products)
        {
            if(pick<product.Weight)return product;
            pick-=product.Weight;
        }
        return Products[^1];
    }
}
public sealed record LocalAeternaMission(int Goal,ImmutableArray<LocalAeternaReward> Rewards);
public sealed record LocalAeternaGroup(int Need,bool Boss);

/// <summary>探险信息的全部规则，内容来自 PVF etc/chn_ilrustrea。</summary>
public sealed record LocalAeternaRules
{
    public required ImmutableArray<int> Required {get;init;}
    public required ImmutableDictionary<int,ImmutableArray<LocalAeternaReward>> LevelRewards {get;init;}
    public required int MissionLevel {get;init;}
    public required ImmutableArray<LocalAeternaMission> Missions {get;init;}
    public required ImmutableArray<int> SlotLevels {get;init;}
    public required uint Catalyst {get;init;}
    public required int CatalystSeconds {get;init;}
    public required ImmutableDictionary<int,LocalAeternaRecipe> Recipes {get;init;}
    public required ImmutableSortedDictionary<int,LocalAeternaGroup> Groups {get;init;}
    public required ImmutableArray<(int Need,uint Item)> MonsterRewards {get;init;}
    public required ImmutableDictionary<uint,int> Pages {get;init;}
    public required ImmutableDictionary<uint,uint> Standard {get;init;}
    public required (int Need,uint Item) UniqueReward {get;init;}
    public required (int Need,uint Item) SynergyReward {get;init;}
    public byte MaximumLevel=>(byte)(Required.Length-1);
    /// <summary>实物对应的图鉴条目；0 表示不属于图鉴。</summary>
    public uint Entry(uint item)
    {
        item=Standard.GetValueOrDefault(item,item);
        return Pages.ContainsKey(item)?item:0;
    }
}

public sealed record LocalAeternaJob(int Recipe,int Finish,int Line);
/// <summary>账号共用的探险进度。Claimed 为已领奖的等级，Missions 和两个 Claims 按位存放。</summary>
public sealed record LocalAeternaProgress
{
    public byte Level {get;init;}=1;
    public int Experience {get;init;}
    public ImmutableSortedSet<int> Claimed {get;init;}=[];
    public long Day {get;init;}
    public int Online {get;init;}
    public int Crafted {get;init;}
    public int Field {get;init;}
    public int Boss {get;init;}
    public int Missions {get;init;}
    public long Week {get;init;}
    public ImmutableArray<LocalAeternaJob?> Slots {get;init;}=[null,null,null,null];
    public ImmutableSortedDictionary<int,int> Counts {get;init;}=ImmutableSortedDictionary<int,int>.Empty;
    public ImmutableSortedSet<uint> Gear {get;init;}=[];
    public ImmutableSortedDictionary<int,int> Groups {get;init;}=ImmutableSortedDictionary<int,int>.Empty;
    public int MonsterClaims {get;init;}
    public int GearClaims {get;init;}
    /// <summary>账号的表情收藏；FaceChoices 为各角色设置的四个快捷格。</summary>
    public ImmutableSortedSet<int> Faces {get;init;}=[];
    public ImmutableSortedDictionary<int,ImmutableArray<int>> FaceChoices {get;init;}=ImmutableSortedDictionary<int,ImmutableArray<int>>.Empty;
    [JsonIgnore] public string Version {get;init;}="";
    /// <summary>存档里还没有这份文档。</summary>
    [JsonIgnore] public bool Fresh {get;init;}

    public LocalAeternaProgress Gain(LocalAeternaRules rules,int amount)
    {
        if(amount<=0||Level>=rules.MaximumLevel)return this;
        byte level=Level;long left=(long)Experience+amount;
        while(level<rules.MaximumLevel&&left>=rules.Required[level+1])left-=rules.Required[++level];
        return this with {Level=level,Experience=level==rules.MaximumLevel?0:(int)left};
    }
    public LocalAeternaProgress Visit(DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        var next=this;
        if(period.Day>Day)next=next with {Day=period.Day,Online=0,Crafted=0,Field=0,Boss=0,Missions=0};
        return period.Week>Week?next with {Week=period.Week,Counts=ImmutableSortedDictionary<int,int>.Empty}:next;
    }
    public LocalAeternaProgress Stay(LocalAeternaRules rules,int seconds)
        =>Level<rules.MissionLevel||seconds<=0?this:this with {Online=(int)Math.Min(rules.Missions[1].Goal,(long)Online+seconds)};
    /// <summary>一场胜利只记一次：经验、当日委托和怪物图鉴一起增加。</summary>
    public LocalAeternaProgress Clear(LocalAeternaRules rules,int group,int experience)
    {
        var next=this;
        if(rules.Groups.GetValueOrDefault(group) is {} kind)
        {
            next=next with {Groups=Groups.SetItem(group,Math.Min(kind.Need,Groups.GetValueOrDefault(group)+1))};
            if(Level>=rules.MissionLevel)next=kind.Boss?next with {Boss=Math.Min(rules.Missions[4].Goal,Boss+1)}
                :next with {Field=Math.Min(rules.Missions[3].Goal,Field+1)};
        }
        return next.Gain(rules,experience);
    }
    public LocalAeternaProgress Collect(LocalAeternaRules rules,IEnumerable<uint> items)
    {
        var gear=Gear.Union(items.Select(rules.Entry).Where(id=>id!=0));
        return gear.Count==Gear.Count?this:this with {Gear=gear};
    }

    public int MissionCount(LocalAeternaRules rules,int index)=>index switch
    {
        0=>1,1=>Online,2=>Crafted,3=>Field,4=>Boss,
        5=>Enumerable.Range(0,5).All(i=>MissionCount(rules,i)>=rules.Missions[i].Goal)?1:0,
        _=>0
    };

    public ImmutableArray<int> FacesOf(int character)=>FaceChoices.TryGetValue(character,out var faces)?faces:[0,0,0,0];
    // N1545 第 3 页：先是角色收藏，再是账号收藏，每行为皮肤号和到期时刻。
    public byte[] FaceList()
    {
        var data=new byte[5+8*Faces.Count];
        data[0]=3;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3),checked((ushort)Faces.Count));
        int at=5;
        foreach(int face in Faces){BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at),face);at+=8;}
        return data;
    }
    public byte[] FaceSelection(int character)
    {
        var data=new byte[17];
        data[0]=3;
        var faces=FacesOf(character);
        for(int i=0;i<4;i++)BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(1+4*i),faces[i]);
        return data;
    }

    // N2015：等级、经验，随后每字节对应一个等级（下标 = 等级-1）是否已领奖。
    public byte[] Profile()
    {
        var data=new byte[105];
        data[0]=Level;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(1),Experience);
        foreach(int level in Claimed)data[4+level]=1;
        return data;
    }
    public byte[] MissionBody(LocalAeternaRules rules)
    {
        var data=new byte[1+6*rules.Missions.Length];
        data[0]=(byte)rules.Missions.Length;
        for(int i=0;i<rules.Missions.Length;i++)
        {
            data[1+6*i]=(byte)i;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2+6*i),MissionCount(rules,i));
            data[6+6*i]=(byte)(Missions>>i&1);
        }
        return data;
    }
    // N2017：四个 9 字节制作槽（配方号、保留 4 字节、完成时刻），从 36 起是每周限次配方的（编号，次数）。
    public byte[] WorkshopBody()
    {
        var data=new byte[56];
        for(int i=0;i<Slots.Length;i++)
            if(Slots[i] is {} job)
            {
                data[9*i]=checked((byte)job.Recipe);
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(9*i+5),job.Finish);
            }
        int at=36;
        foreach(var (recipe,count) in Counts)
        {
            data[at++]=checked((byte)recipe);
            data[at++]=checked((byte)count);
        }
        return data;
    }
    public byte[] MonsterBook(LocalAeternaRules rules)
    {
        var data=new byte[8+9*rules.Groups.Count];
        BinaryPrimitives.WriteInt32LittleEndian(data,MonsterClaims);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4),rules.Groups.Count);
        int at=8;
        foreach(var (id,group) in rules.Groups)
        {
            int count=Groups.GetValueOrDefault(id);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at),id);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at+4),count);
            data[at+8]=(byte)(count>=group.Need?1:0);
            at+=9;
        }
        return data;
    }
    public byte[] GearBook()
    {
        var data=new byte[6+4*Gear.Count];
        data[0]=(byte)(GearClaims&1);data[1]=(byte)(GearClaims>>1&1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2),Gear.Count);
        int at=6;
        foreach(uint id in Gear){BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at),id);at+=4;}
        return data;
    }
}

public enum LocalAeternaClaimKind {Level,Mission,Book}
/// <summary>读取进度，同时记入在线秒数和新获得的图鉴装备；内容有变化才写存档。</summary>
public sealed record LocalAeternaVisitCommand(int Seconds=0,ImmutableArray<uint> Gear=default):SessionCommand;
public sealed record LocalAeternaClaimCommand(LocalAeternaClaimKind Kind,int Index,int Page=0):SessionCommand;
public sealed record LocalAeternaCraftCommand(int Action,int Slot,int Value):SessionCommand;
public sealed record LocalAeternaCapsuleCommand(ushort Slot,uint Item,int Experience):SessionCommand;
public sealed record LocalAeternaFaceCommand(ushort Slot,uint Item,int Face):SessionCommand;
public sealed record LocalAeternaFaceChoiceCommand(ImmutableArray<int> Faces):SessionCommand;
/// <summary>精髓把背包里的一件传说装备原地换成史诗。</summary>
public sealed record LocalAeternaEssenceCommand(ushort Slot,uint Item,int Target,ImmutableDictionary<uint,uint> Upgrades):SessionCommand;
public sealed record LocalAeternaOutcome(bool Ok,LocalAccountSnapshot Account,LocalAeternaProgress? Progress,
    LocalAssetsSnapshot? Assets=null,string? Reason=null,LocalAeternaProduct? Product=null):IModuleOutcome
{
    public string Status=>Ok?"Aeterna":"AeternaRejected";
    public ImmutableArray<IModuleState> StateChanges=>Ok&&Assets is {} assets?[Account,assets]:[];
}
public interface ILocalAeternaStore
{
    Task<LocalAeternaProgress> ReadAeternaAsync(LocalAccountSnapshot account,CancellationToken token);
    Task<LocalAeternaProgress> SaveAeternaAsync(LocalAccountSnapshot account,LocalAeternaProgress before,LocalAeternaProgress after,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareAeternaAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalAssetsSnapshot next,
        LocalAeternaProgress before,LocalAeternaProgress after,CancellationToken token,Guid evolved=default);
}

public static class LocalAeternaProgressRules
{
    private static InvalidDataException Refuse(string text)=>LocalUseItemRules.Refuse(text);
    /// <summary>首次建档：并入本角色此前留在胜利收据里的经验，并登记现有装备。</summary>
    public static LocalAeternaProgress Open(LocalAeternaRules rules,LocalAeternaProgress fresh,LocalAssetsSnapshot assets)
    {
        long earned=assets.Receipts.Values.Where(x=>x.Key.StartsWith(LocalAeternaEncounter.ClearPrefix,StringComparison.Ordinal))
            .Sum(x=>(long)LocalAeternaEncounter.Victory(x.Result).Experience);
        return fresh.Gain(rules,(int)Math.Min(int.MaxValue,earned))
            .Collect(rules,LocalItemRules.All(assets).Select(x=>x.Template.TemplateId));
    }

    public static (LocalAeternaProgress Next,ImmutableArray<LocalAeternaReward> Rewards) Claim(
        LocalAeternaRules rules,LocalAeternaProgress state,LocalAeternaClaimCommand request)
    {
        int index=request.Index;
        switch(request.Kind)
        {
            case LocalAeternaClaimKind.Level:
                if(rules.LevelRewards.GetValueOrDefault(index) is not {IsDefaultOrEmpty:false} level)throw Refuse("这一等级没有奖励。");
                if(index>state.Level)throw Refuse($"探险等级达到 {index} 级后才能领取。");
                if(state.Claimed.Contains(index))throw Refuse("本账号已经领取过这一档。");
                return (state with {Claimed=state.Claimed.Add(index)},level);
            case LocalAeternaClaimKind.Mission:
                if(index<0||index>=rules.Missions.Length)throw Refuse("委托不存在，请重新打开窗口。");
                if(state.Level<rules.MissionLevel)throw Refuse($"探险等级达到 {rules.MissionLevel} 级后才能领取委托奖励。");
                if((state.Missions>>index&1)!=0)throw Refuse("今天已领取过这项委托奖励。");
                if(state.MissionCount(rules,index)<rules.Missions[index].Goal)throw Refuse("委托还未完成。");
                return (state with {Missions=state.Missions|1<<index},rules.Missions[index].Rewards);
        }
        // 页 3 是怪物图鉴的五个阶段，页 4 是专属装备，页 5 是两张功能型装备页共用的一份。
        if(request.Page==3&&index>=0&&index<rules.MonsterRewards.Length)
        {
            if((state.MonsterClaims>>index&1)!=0)throw Refuse("本账号已领取过这一档怪物图鉴奖励。");
            if(state.MonsterClaims!=(1<<index)-1)throw Refuse("请按顺序领取怪物图鉴奖励。");
            var (need,item)=rules.MonsterRewards[index];
            int done=rules.Groups.Count(g=>state.Groups.GetValueOrDefault(g.Key)>=g.Value.Need);
            if(done<need)throw Refuse($"怪物图鉴已解锁 {done}/{need} 种。");
            return (state with {MonsterClaims=state.MonsterClaims|1<<index},[new(item,1)]);
        }
        if(request.Page is 4 or 5&&index==0)
        {
            int bit=request.Page-3;
            if((state.GearClaims&bit)!=0)throw Refuse("本账号已领取过这一类装备图鉴奖励。");
            int Count(int page)=>state.Gear.Count(id=>rules.Pages.GetValueOrDefault(id)==page);
            int have=bit==1?Count(1):Math.Max(Count(2),Count(3));
            var (need,item)=bit==1?rules.UniqueReward:rules.SynergyReward;
            if(have<need)throw Refuse($"装备图鉴已收集 {have}/{need} 件。");
            return (state with {GearClaims=state.GearClaims|bit},[new(item,1)]);
        }
        throw Refuse("图鉴奖励不存在，请重新打开窗口。");
    }

    /// <summary>制作槽的一次操作。成品在扣材料时就已确定，背包放不下不会改变结果。</summary>
    public static (LocalAeternaProgress Next,ImmutableArray<LocalAeternaReward> Costs,LocalAeternaProduct? Product) Craft(
        LocalAeternaRules rules,LocalAeternaProgress state,LocalAeternaCraftCommand request,long now,int pick)
    {
        int slot=request.Slot,value=request.Value;
        if(slot<0||slot>=rules.SlotLevels.Length)throw Refuse("制作槽不存在，请重新打开窗口。");
        if(state.Level<rules.SlotLevels[slot])throw Refuse($"这个制作槽需要探险等级 {rules.SlotLevels[slot]} 级。");
        var job=state.Slots[slot];
        switch(request.Action)
        {
            case 0:
            {
                if(job is not null)throw Refuse("这个制作槽正在使用。");
                if(rules.Recipes.GetValueOrDefault(value) is not {} recipe)throw Refuse("没有这项制作。");
                if(state.Level<recipe.Level)throw Refuse($"这项制作需要探险等级 {recipe.Level} 级。");
                int used=state.Counts.GetValueOrDefault(value);
                if(recipe.WeeklyLimit>0&&used>=recipe.WeeklyLimit)throw Refuse("本周该配方的制作次数已用完。");
                return (state with
                {
                    Slots=state.Slots.SetItem(slot,new(value,checked((int)(now+recipe.Seconds)),recipe.Roll(pick).Line)),
                    Counts=recipe.WeeklyLimit>0?state.Counts.SetItem(value,used+1):state.Counts
                },recipe.Materials,null);
            }
            case 1:
            {
                if(job is null||job.Recipe!=value||rules.Recipes.GetValueOrDefault(value) is not {} recipe)throw Refuse("制作槽内没有对应的成品。");
                if(now<job.Finish)throw Refuse($"制作尚未完成，还需 {job.Finish-now} 秒。");
                var product=recipe.Products.Single(x=>x.Line==job.Line);
                var next=state with {Slots=state.Slots.SetItem(slot,null)};
                if(state.Level>=rules.MissionLevel)next=next with {Crafted=Math.Min(rules.Missions[2].Goal,state.Crafted+1)};
                return (next.Collect(rules,[product.Item]),[],product);
            }
            case 2:
            {
                if(job is null||now>=job.Finish)throw Refuse("没有正在制作的物品。");
                if(value<1||value>(job.Finish-now)/rules.CatalystSeconds+1)throw Refuse("加速数量超出剩余时间，请重新选择。");
                return (state with {Slots=state.Slots.SetItem(slot,job with
                    {Finish=(int)Math.Max(now,job.Finish-(long)value*rules.CatalystSeconds)})},[new(rules.Catalyst,(uint)value)],null);
            }
            default:throw Refuse("制作请求无效，请重新打开窗口。");
        }
    }

    /// <summary>从背包凑齐材料。制作请求不带装备格，强化、附魔、锁定过的装备不会被当作材料。</summary>
    public static ImmutableArray<LocalAssetDebit> Spend(LocalAssetsSnapshot assets,ImmutableArray<LocalAeternaReward> costs,
        long now,Func<uint,string?> name)
    {
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var (item,count) in costs)
        {
            uint left=count;
            foreach(var row in LocalItemRules.All(assets).Where(x=>x.Location is 0 or LocalItemRules.CommonInventoryLocation&&x.Template.TemplateId==item
                &&!x.Attributes.Locked&&!(x.Attributes.ExpiresAt<=now)&&LocalItemRules.OrdinaryNew(x)).OrderBy(x=>x.Slot))
            {
                uint take=Math.Min(left,row.Count);
                debits.Add(new(row.InstanceId,take,row));left-=take;
                if(left==0)break;
            }
            if(left!=0)throw Refuse($"{name(item)??"材料 "+item} 不足，还差 {left} 个可用的。");
        }
        return debits.ToImmutable();
    }
}

public sealed class LocalAeternaExecutor(ILocalAeternaStore store,ILocalAssetsStore inventory,Func<LocalAeternaRules> source,
    Func<uint,LocalItemTemplate?> prepare,Func<uint,string?> name,ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalAeternaVisitCommand or LocalAeternaClaimCommand or LocalAeternaCraftCommand or LocalAeternaCapsuleCommand
            or LocalAeternaFaceCommand or LocalAeternaFaceChoiceCommand or LocalAeternaEssenceCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAeternaProgress? state=null;
        CommandEffect Reject(string? reason)=>new("LocalAeterna",new LocalAeternaOutcome(false,account,state,Reason:reason));
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))return Reject("Account owner is retired");
        try
        {
            var rules=source();
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            var saved=await store.ReadAeternaAsync(account,token);
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await inventory.ReadAssetsAsync(account,token);
            state=(saved.Fresh?LocalAeternaProgressRules.Open(rules,saved,assets):saved).Visit(now);
            if(command is LocalAeternaVisitCommand visit)
            {
                var stayed=state.Stay(rules,visit.Seconds).Collect(rules,visit.Gear.IsDefault?[]:visit.Gear);
                state=saved.Fresh||stayed!=saved?await store.SaveAeternaAsync(account,saved,stayed,token):saved;
                return new("LocalAeterna",new LocalAeternaOutcome(true,account,state));
            }
            if(command is LocalAeternaFaceChoiceCommand choice)
            {
                if(choice.Faces.Any(face=>face!=0&&!state.Faces.Contains(face)))return Reject("只能选择已经拥有的表情。");
                state=await store.SaveAeternaAsync(account,saved,state with {FaceChoices=state.FaceChoices.SetItem(character.Id,choice.Faces)},token);
                return new("LocalAeterna",new LocalAeternaOutcome(true,account,state));
            }
            LocalAssetsRules.Validate(assets,account);
            LocalItemAsset? upgraded=null;
            var next=state;LocalAeternaProduct? product=null;
            ImmutableArray<LocalAeternaReward> rewards=[];ImmutableArray<LocalAssetDebit> debits=[];
            long seconds=now.ToUnixTimeSeconds();
            switch(command)
            {
                case LocalAeternaClaimCommand claim:
                    (next,rewards)=LocalAeternaProgressRules.Claim(rules,state,claim);break;
                case LocalAeternaCraftCommand craft:
                    (next,var costs,product)=LocalAeternaProgressRules.Craft(rules,state,craft,seconds,Random.Shared.Next(1000000));
                    debits=LocalAeternaProgressRules.Spend(assets,costs,seconds,name);
                    if(product is not null)rewards=[new(product.Item,product.Count)];
                    break;
                case LocalAeternaCapsuleCommand capsule:
                    if(capsule.Experience>0&&state.Level>=rules.MaximumLevel)throw LocalUseItemRules.Refuse("探险等级已满。");
                    var row=LocalUseItemRules.Source(assets,capsule.Slot,capsule.Item,now.ToUnixTimeMilliseconds());
                    debits=[new(row.InstanceId,1,row)];next=state.Gain(rules,capsule.Experience);break;
                case LocalAeternaFaceCommand face:
                    if(state.Faces.Contains(face.Face))throw LocalUseItemRules.Refuse("本账号已有这个表情，道具已保留。");
                    var ticket=LocalUseItemRules.Source(assets,face.Slot,face.Item,now.ToUnixTimeMilliseconds());
                    debits=[new(ticket.InstanceId,1,ticket)];next=state with {Faces=state.Faces.Add(face.Face)};break;
                case LocalAeternaEssenceCommand essence:
                    var soul=LocalUseItemRules.Source(assets,essence.Slot,essence.Item,now.ToUnixTimeMilliseconds());
                    var gear=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==essence.Target
                        &&x.Template.Kind is LocalItemKind.Equipment or LocalItemKind.Weapon);
                    if(gear is null||!essence.Upgrades.TryGetValue(gear.Template.TemplateId,out uint epic))
                        throw LocalUseItemRules.Refuse("请选择与精髓匹配的永恒系列辅助型传说装备。");
                    if(gear.Attributes.Locked)throw LocalUseItemRules.Refuse("装备已锁定，请先解锁。");
                    debits=[new(soul.InstanceId,1,soul)];
                    // 只换模板，强化、增幅、徽章和附魔都跟着原件保留。
                    upgraded=gear with {Template=prepare(epic)??throw new InvalidDataException("Expedition item is unavailable: "+epic)};
                    break;
            }
            var grants=rewards.Select(reward=>
            {
                var template=prepare(reward.Item)??throw new InvalidDataException("Expedition item is unavailable: "+reward.Item);
                return LocalGiftBoxRules.Grant(template,reward.Count,now,
                    template.Kind==LocalItemKind.Stackable?null:(uint)Random.Shared.Next(1,999999999));
            }).ToImmutableArray();
            LocalAssetsSnapshot after;
            try{after=LocalAssetMutations.PlanChange(account,assets,debits,grants,new());}
            catch(InvalidDataException full) when(full.Data[LocalAssetMutations.FullBagKey] is string bag)
            {throw LocalUseItemRules.Refuse($"{bag}已满，请整理后再领取。");}
            if(upgraded is not null)
            {
                LocalItemRules.Validate(upgraded,assets);
                after=LocalItemRules.WithItems(after,LocalItemRules.All(after).Select(row=>row.InstanceId==upgraded.InstanceId?upgraded:row));
            }
            var write=await store.PrepareAeternaAsync(account,assets,after,saved,next,token,upgraded?.InstanceId??default);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,after);
                return new("LocalAeterna",Prepared:new LocalDungeonPreparedEffect(write,
                    new("LocalAeterna",new LocalAeternaOutcome(true,write.ProposedAccount,next,write.ProposedAssets,Product:product)),
                    Reject("Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Account changed");}
        catch(LocalEntryPersistenceException error){return Reject("Persistence:"+error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
    }
}
