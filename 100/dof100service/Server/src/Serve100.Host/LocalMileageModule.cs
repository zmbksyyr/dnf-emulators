using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 积分商店目录：PVF etc/mileageshop.etc，国服限定商店在 etc/mileageshop_chn.etc。
/// [item] 每行14项：SKU 道具 数量 0 积分价 0 0 0 `名称` 分类 0 -1 `` -1；[avatar] 等每行13项：SKU 道具 数量 0 积分价 0 0 0 0 0 -1 -1 ``。
/// 国服文件 [item]/[item second] 每行9项：SKU 道具 数量 0 积分价 0 `名称` 分类 0。
/// 限购两种都按账号：[buy restrict item] 每行5项 限制编号 SKU 周期 次数 范围；[purchasing limit] 每行6项 SKU 次数 0 0 0 0，不重置。积分魔袋数值取物品 [action type] `[add mileage]` N。
/// </summary>
public sealed class LocalMileageCatalog : ILocalMileageCatalog
{
    private readonly Dictionary<uint,LocalMileageOffer> _offers=new();
    private readonly ConcurrentDictionary<uint,uint> _bags=new();
    private readonly PvfResourceProvider _resources;
    private IReadOnlyDictionary<long,string>? _stackables;
    public int Count=>_offers.Count;

    public LocalMileageCatalog(PvfResourceProvider resources,Action<uint> prepare)
    {
        _resources=resources;
        Load("etc/mileageshop.etc",14,prepare);
        Load("etc/mileageshop_chn.etc",9,prepare);
    }
    public static ImmutableArray<LocalMileageAchievementRule> Achievements(PvfResourceProvider resources)
        =>Achievements(resources.ReadText("etc/chn_mileageshopmission.etc",1048576));

    // 37.9.13.0 053EA730 同表读取任务、里程碑与可选成就。053EB276 进入成就行，
    // 053EB3DB 与普通任务共用 condition list，053EB4ED 循环读两个整数作为一档。
    // 当前国服表缺成就行。仅接收能按类型和完整条件列表映射到现有计数器的行。
    internal static ImmutableArray<LocalMileageAchievementRule> Achievements(string script)
    {
        static string? Conditions(string block)
        {
            var list=Regex.Match(block,@"\[condition list\]([\s\d]*)\[/condition list\]");
            if(list.Success)return string.Join(',',Regex.Matches(list.Groups[1].Value,@"\d+").Select(n=>n.Value));
            return block.Contains("[condition list]",StringComparison.Ordinal)?null:"";
        }
        var tasks=new Dictionary<(string Type,string Conditions),int>();
        foreach(Match task in Regex.Matches(script,@"\[mission info\]([\s\S]*?)\[/mission info\]"))
        {
            var content=task.Groups[1].Value;
            string type=Regex.Match(content,@"\[mission type\]\s*`([^`]+)`").Groups[1].Value;
            if(type!=""&&int.TryParse(Regex.Match(content,@"\[mission index\]\s*(\d+)").Groups[1].Value,out int index)
                &&index is >=1 and <=10&&Conditions(content) is {} conditions)tasks[(type,conditions)]=index;
        }
        var result=ImmutableArray.CreateBuilder<LocalMileageAchievementRule>();
        foreach(Match section in Regex.Matches(script,@"\[achievement info\]([\s\S]*?)\[/achievement info\]"))
        {
            var block=section.Groups[1].Value;
            // 053EB2E0、053EB32B、053EB383 依次读取编号和两组枚举。
            // 只查已证实与任务共用的类型值，不能用成就名称推算条件。
            var head=Regex.Match(block,@"^\s*\[[^\[\]/]+\]\s*(\d+)\s*\[[^\[\]/]+\]\s*`[^`]*`\s*\[[^\[\]/]+\]\s*`([^`]+)`");
            if(!head.Success||!int.TryParse(head.Groups[1].Value,out int id)||id<1||Conditions(block) is not {} filter||
                !tasks.TryGetValue((head.Groups[2].Value,filter),out int task))continue;
            // 不把一串条件编号当作奖励。只匹配唯一的成对整数列表。
            var tiers=Regex.Matches(block,@"\[(?!condition list\])([^\[\]/]+)\]([\s\d]+)\[/\1\]");
            if(tiers.Count!=1)continue;
            var numbers=Regex.Matches(tiers[0].Groups[2].Value,@"\d+").Select(m=>int.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
            if(numbers.Length==0||numbers.Length%2!=0)continue;
            result.Add(new(id,task,[..numbers.Chunk(2).Select(p=>(p[0],p[1]))]));
        }
        return result.ToImmutable();
    }
    private void Load(string path,int itemWidth,Action<uint> prepare)
    {
        string text;
        try{text=_resources.ReadText(path,1024*1024);}
        catch(Exception ex) when(ex is FileNotFoundException or InvalidDataException){return;}
        var limits=Limits(text);
        foreach(var (section,width) in new[]{("item",itemWidth),("item second",itemWidth),("item event",itemWidth),("avatar",13),("premium",13),("creature",13),("package",13)})
        {
            var block=Regex.Match(text,@"\["+Regex.Escape(section)+@"\](.*?)\[/"+Regex.Escape(section)+@"\]",RegexOptions.Singleline);
            if(!block.Success)continue;
            var tokens=Regex.Matches(block.Groups[1].Value,@"`[^`]*`|-?\d+").Select(m=>m.Value).ToArray();
            if(tokens.Length==0||tokens.Length%width!=0)continue;
            for(int i=0;i<tokens.Length;i+=width)
            {
                if(!uint.TryParse(tokens[i],NumberStyles.None,CultureInfo.InvariantCulture,out uint sku)
                    ||!uint.TryParse(tokens[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                    ||!uint.TryParse(tokens[i+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint count)
                    ||!uint.TryParse(tokens[i+4],NumberStyles.None,CultureInfo.InvariantCulture,out uint price)
                    ||sku==0||id==0||count==0)continue;
                // 本版 PVF 里不存在的道具（17 件）准备失败就不上架。
                try{prepare(id);}catch(Exception ex) when(ex is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException){continue;}
                _offers.TryAdd(sku,new(sku,id,count,price){Limits=limits.Where(row=>row.Sku==sku).Select(row=>row.Limit).ToImmutableArray()});
            }
        }
    }
    internal static ImmutableArray<(uint Sku,LocalMileageLimit Limit)> Limits(string text)
    {
        uint[] Row(string section)=>Regex.Match(text,@"\["+Regex.Escape(section)+@"\]([\s\d]*)\[/"+Regex.Escape(section)+@"\]") is {Success:true} block
            ?Regex.Matches(block.Groups[1].Value,@"\d+").Select(m=>uint.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray():[];
        var rows=ImmutableArray.CreateBuilder<(uint,LocalMileageLimit)>();
        foreach(var row in Row("buy restrict item").Chunk(5))
            if(row is [>0 and var key,>0 and var sku,var period,>0 and var count,1]&&Enum.IsDefined((LocalCashPurchasePeriod)period))
                rows.Add((sku,new(key,(LocalCashPurchasePeriod)period,count)));
        foreach(var row in Row("purchasing limit").Chunk(6))
            if(row is [var sku,>0 and var count,..]&&LocalMileageRules.IsProductKey(sku))
                rows.Add((sku,new(sku,LocalCashPurchasePeriod.Lifetime,count)));
        return rows.ToImmutable();
    }
    public LocalMileageOffer? Find(uint sku)=>_offers.GetValueOrDefault(sku);
    public uint BagAmount(uint templateId)=>_bags.GetOrAdd(templateId,id=>
    {
        try
        {
            _stackables??=_resources.ReadCommerceIndex("stackable").Entries;
            if(_stackables.GetValueOrDefault(id) is not {} path)return 0;
            string text=_resources.ReadText(path.StartsWith("stackable/",StringComparison.Ordinal)?path:"stackable/"+path,1024*1024);
            var match=Regex.Match(text,@"`\[add mileage\]`\s+(\d+)");
            return match.Success&&uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint amount)?amount:0;
        }
        catch(Exception ex) when(ex is FileNotFoundException or InvalidDataException){return 0;}
    });
}

public static class LocalMileagePackets
{
    // 成品服抓包 20261217-145343 / 20261222-012611：0/413 登录 = U8 0 | U32 余额 | U32 累计获得 | U32 当日获得（16B）；
    // 0/524 变动 = U8 0 | U32 变动前 | U32 变动后 | U32 累计获得 | U32 当日获得（24B）。累计/当日见 LocalMileageLedger。
    public static byte[] Login(long balance)=>Login(balance,balance,0);
    public static byte[] Login(long balance,long earned,long daily)
        =>new PacketWriter(16).U8(0).U32((uint)balance).U32((uint)earned).U32((uint)daily).Raw(new byte[3]).Bytes();
    public static byte[] Change(long before,long after)=>Change(before,after,after,0);
    public static byte[] Change(long before,long after,long earned,long daily)
        =>new PacketWriter(24).U8(0).U32((uint)before).U32((uint)after).U32((uint)earned).U32((uint)daily).Raw(new byte[7]).Bytes();
}

public static class LocalMileageModule
{
    /// <summary>C64 首字节 01 = 积分付款（成品服抓包 @1087/@1092），其余格式与点券购物车相同。</summary>
    public static bool IsMileagePurchase(WirePacket packet)=>packet.Body.Length>0&&packet.Body[0]==1;

    public static async ValueTask<RouteResult> BuyAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
        if(!IsMileagePurchase(packet))
        {
            await Send(1,64,LocalCommercePackets.CashRejected(0));
            return new("LocalMileageRejected","Invalid mileage payment selector");
        }
        var body=packet.Body.ToArray();body[0]=0;
        LocalCashSelection[] rows;
        try{rows=LocalCommercePackets.ReadCashSelections(body);}
        catch(ProtocolException ex){await Send(1,64,LocalCommercePackets.CashRejected(0));return new("LocalMileageRejected",ex.Message);}
        // Mileage has no coupon debit. Never silently discard a requested coupon or charge the full price.
        if(rows.Any(row=>row.CouponTemplate!=0))
        {
            await Send(1,64,LocalCommercePackets.CashRejected(rows[0].Commodity));
            return new("LocalMileageRejected","Mileage cart has no coupon payment");
        }
        // Reuse the transaction receipt for a resend, including a free offer. Keep separate selections and sessions distinct.
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        string intent=FormattableString.Invariant($"buy:{context.Session.Id:N}:{account?.Epoch}:{account?.Selected?.Id}:{packet.Sequence}:{Convert.ToHexString(body)}");
        var operation=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(intent)).AsSpan(0,16));
        var effect=await context.Session.SubmitAsync(new LocalMileageBuyCommand(packet.Sequence,[..rows.Select(r=>r.Commodity)],operation.ToString("N")),token);
        var outcome=effect.Outcome as LocalMileageOutcome??throw new ProtocolException("Mileage owner omitted its result");
        if(outcome.Result==LocalMileageStatus.LeaseLost)throw new ProtocolException("Mileage account owner is retired");
        await context.RecordResultAsync("LocalMileage"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {Skus=rows.Select(r=>r.Commodity),outcome.Before,outcome.After,outcome.Reason}));
        if(outcome.Result!=LocalMileageStatus.Bought)
        {
            await Send(1,64,LocalCommercePackets.CashRejected(rows[0].Commodity,outcome.Result==LocalMileageStatus.InsufficientMileage?(ushort)11:(ushort)20));
            return new("LocalMileage"+outcome.Result,outcome.Reason);
        }
        // A free mileage product refreshes the current balance (413). Only a debit emits 524.
        var delta=rows.Length==1?PurchaseDelta(outcome):null;
        for(int i=0;i<rows.Length;i++)await Send(1,64,LocalCommercePackets.CashBought(rows[i].Commodity,(uint)i,(uint)(rows.Length-1),-1));
        var (earned,daily)=await LocalMileageLedger.ReadAsync(context,outcome.After,token);
        if(outcome.Before==outcome.After)await Send(0,413,LocalMileagePackets.Login(outcome.After,earned,daily));
        else await Send(0,524,LocalMileagePackets.Change(outcome.Before,outcome.After,earned,daily));
        if(delta is not null && outcome.Assets is {} saved)
        {
            await Send(0,14,delta);
            if(saved.CashPurchases.Keys.Any(id=>!LocalNpcPurchaseRules.IsCounter(id)) || context.CharacterCashPurchaseLimits?.Count>0 || context.CashPurchasePolicies?.Count>0)
                await Send(0,851,LocalCommerceModule.CashLimitsPacket(saved,context.CashPurchaseLimits,character:outcome.Account.Selected,
                    characterLimits:context.CharacterCashPurchaseLimits,policies:context.CashPurchasePolicies,characterPolicies:context.CharacterCashPurchasePolicies));
        }
        else await ProjectAsync(outcome,packet.Sequence,context,token);
        return new("LocalMileageBought",null);
    }

    // Only the single ordinary stack case is confirmed. Other containers still need their full projection.
    private static byte[]? PurchaseDelta(LocalMileageOutcome outcome)
    {
        if(outcome.RefreshSpecialAssets || outcome.BeforePurchase is not {} before || outcome.Assets is not {} after)return null;
        var prior=LocalItemRules.All(before).ToDictionary(row=>row.InstanceId);
        LocalItemAsset? changed=null;
        foreach(var row in LocalItemRules.All(after))
        {
            if(prior.Remove(row.InstanceId,out var old) && LocalItemRules.Same(old,row))continue;
            if(changed is not null || row.Location!=0 || row.Template.Kind!=LocalItemKind.Stackable
                || old is not null && (old.Location!=0 || old.Slot!=row.Slot || old.Count>=row.Count))return null;
            changed=row;
        }
        return prior.Count==0 && changed is not null
            ?LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(changed)],[]):null;
    }

    private static async ValueTask ProjectAsync(LocalMileageOutcome outcome,ushort sequence,RouteContext context,CancellationToken token)
    {
        if(outcome.Assets is not {} assets||outcome.Account.Selected is not {} character)return;
        await LocalAssetsModule.ProjectGameplayAsync(context,sequence,outcome.Account,assets,token);
        if(outcome.RefreshSpecialAssets)foreach(var projection in LocalSpecialAssetsModule.BuildProjection(character,assets,context.PetNames))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,sequence,projection.Body),token);
    }

    /// <summary>C507 action72（积分魔袋）成功只同步来源槽与积分，不发 1/507。</summary>
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,new BagHandler(route.Value)):route;
    }
    private sealed class BagHandler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalQuestTicketPackets.Read(packet.Body);
            if(use.Action!=LocalMileageRules.BagAction)return await inner.HandleAsync(packet,context,token);
            if(use.List!=0||use.Reserved!=0||use.Argument0!=0||use.Argument1!=0)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,507,packet.Sequence,LocalQuestTicketPackets.Rejected(use)),token);
                return new("LocalMileageRejected","Mileage bag requires an ordinary source and no extra arguments");
            }
            // 同一连接重发同一栈的使用请求时，复用资产事务的积分回执键。
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var source=before?.Items.FirstOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
            var intent=FormattableString.Invariant($"bag:{context.Session.Id:N}:{source?.InstanceId:N}:{use.Slot}:{packet.Sequence}");
            var operation=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(intent)).AsSpan(0,16));
            var effect=await context.Session.SubmitAsync(new LocalMileageBagCommand(packet.Sequence,use.Slot,operation.ToString("N")),token);
            var outcome=effect.Outcome as LocalMileageOutcome??throw new ProtocolException("Mileage owner omitted its result");
            if(outcome.Result==LocalMileageStatus.LeaseLost)throw new ProtocolException("Mileage account owner is retired");
            await context.RecordResultAsync("LocalMileage"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new{use.Slot,outcome.Before,outcome.After,outcome.Reason}));
            if(outcome.Result!=LocalMileageStatus.BagUsed)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,507,packet.Sequence,LocalQuestTicketPackets.Rejected(use)),token);
                return new("LocalMileage"+outcome.Result,outcome.Reason);
            }
            var assets=outcome.Assets??throw new ProtocolException("Mileage bag use omitted its committed inventory");
            var remaining=assets.Items.SingleOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
            var delta=remaining is null
                ?LocalAssetsPackets.OrdinaryBagDelta(null,[],[use.Slot])
                :LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(remaining)],[]);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,delta),token);
            var (earned,daily)=await LocalMileageLedger.ReadAsync(context,outcome.After,token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,524,packet.Sequence,LocalMileagePackets.Change(outcome.Before,outcome.After,earned,daily)),token);
            return new("LocalMileageBagUsed",null);
        }
    }
}
