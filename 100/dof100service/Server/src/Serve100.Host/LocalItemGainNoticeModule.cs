using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 物品入包提示。客户端收到 0/14 新增行时自己打印“获得[名称]N个”，0/13 整包刷新不会，
/// 所以在刷新普通背包、装扮栏和宠物栏之前先补发只含新增行的 0/14。
/// 没有原生提示的容器才发文字，格式为“来源 · 名称 ×数量 已放入栏位”。按已提交库存的数量差计算，不区分来源。
/// </summary>
public static class LocalItemGainNoticeModule
{
    // 地面拾取由 0/39 触发客户端自带提示，只推进基线，不再发文字。
    private const ushort PickupOpcode=43;
    // ACK27 成功时客户端插入产物并自带“获得[名称]1个”；失败时没有。
    private const ushort BoxOpcode=27;
    // 分解回执让客户端插入产物并自带“获得[名称]N个”。
    private const ushort DisassemblyOpcode=26;
    private const ushort BagOpcode=13,BagDeltaOpcode=14;
    private const int LineLength=52;

    public sealed record Holdings(Guid Owner,long Epoch,int Character,ImmutableArray<LocalItemAsset> Items,
        ImmutableArray<LocalWeaponAsset> Weapons,ImmutableArray<LocalSpecialAsset> Special,ImmutableArray<LocalTalismanRow>? Talismans)
    {
        public ImmutableDictionary<int,LocalItemAsset> StoredTitles {get;init;}=ImmutableDictionary<int,LocalItemAsset>.Empty;
        public bool SameOwner(Holdings other)=>Owner==other.Owner&&Epoch==other.Epoch&&Character==other.Character;
        public bool SameRows(Holdings other)=>Items==other.Items&&Weapons==other.Weapons&&Special==other.Special
            &&StoredTitles==other.StoredTitles&&Nullable.Equals(Talismans,other.Talismans);
    }
    private sealed class Baseline
    {
        public Holdings? Value;
        // 自 Value 以来客户端已经自己提示过的物品。
        public readonly HashSet<uint> Native=[];
        public void Advance(Holdings value){Value=value;Native.Clear();}
    }
    // 基线跟随会话。网页 GM 等在请求之外入包的物品，由下一次请求补发。
    private static readonly ConditionalWeakTable<GameSession,Baseline> Baselines=new();

    /// <summary>已由专用提示或客户端窗口说明的入包，只推进基线。</summary>
    public static void Settle(GameSession session)
    {
        if(Read(session.Snapshot) is not {} current)return;
        var baseline=Baselines.GetOrCreateValue(session);
        lock(baseline)baseline.Advance(current);
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Func<uint,string?> itemName)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(route.Value,itemName)):route;
    }

    private sealed class Handler(IFrameHandler inner,Func<uint,string?> itemName):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,Attach(context),token);
            if(Read(context.Session.Snapshot) is not {} current)return result;
            var baseline=Baselines.GetOrCreateValue(context.Session);
            Holdings? before;HashSet<uint> announced;
            lock(baseline){before=baseline.Value;announced=[..baseline.Native];baseline.Advance(current);}
            if(before is null||ClientAnnounces(packet,result))return result;
            // 已达成任务格首次穿戴才生成实例。只排除这一件已在簿内取得的称号，保留同期其他入包提示。
            if(packet.Opcode==405&&result.Outcome=="LocalPhysicalTitleMoved"
                &&context.Session.Snapshot.Get<LocalInventoryActionReplay>()?.Request is
                    {Action:LocalInventoryAction.WithdrawTitle,List:3} wear
                &&!before.StoredTitles.ContainsKey(wear.Target*256+wear.Material))
                announced.Add(wear.Template);
            string? name=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Name;
            string? source=packet.Class!=1?null:packet.Opcode switch
            {
                95 or 134=>"邮箱 · "+name,1768=>"探险记 · "+name,1829=>"圣者遗物箱",1859=>"永恒大陆 · 探险等级奖励",
                1860=>"永恒大陆 · 每日委托",1861=>"永恒大陆 · 制作完成",1862=>"永恒大陆 · 图鉴奖励",_=>null
            };
            foreach(string line in Lines(Gains(before,current).Where(row=>!announced.Contains(row.Template)).ToArray(),itemName,source))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                    packet.Sequence,LocalServerNoticePackets.SystemLine(line)),token);
            return result;
        }
    }

    /// <summary>包住发送口：记录客户端已自己提示的物品，并在整包刷新前补发新增行。请求之外的主动推送也要先包一层。</summary>
    public static RouteContext Attach(RouteContext context)=>context with {SendAsync=async (frame,cancel)=>
    {
        if(frame.Length>3&&frame[0]==1&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==DisassemblyOpcode
            &&Baselines.TryGetValue(context.Session,out var taken)&&Read(context.Session.Snapshot) is {} parts)
            lock(taken)
                if(taken.Value is {} earlier)taken.Native.UnionWith(Gains(earlier,parts).Select(row=>row.Template));
        if(frame.Length>3&&frame[0]==0&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) is BagOpcode or BagDeltaOpcode
            &&Baselines.TryGetValue(context.Session,out var baseline))
        {
            byte[]? delta=null;ushort sequence=0;
            lock(baseline)
            {
                if(baseline.Value is {} before)
                {
                    bool full=BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==BagOpcode;
                    if(!full||Read(context.Session.Snapshot) is {} held&&before.SameOwner(held)&&!before.SameRows(held))
                    {
                        var wire=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);sequence=wire.Sequence;
                        if(full)delta=NativeDelta(before,Read(context.Session.Snapshot)!,wire.Body,baseline.Native);
                        baseline.Native.UnionWith(Announced(before,[delta??(full?[]:wire.Body)]));
                    }
                }
            }
            if(delta is not null)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,BagDeltaOpcode,sequence,delta),cancel);
        }
        await context.SendAsync(frame,cancel);
    }};

    /// <summary>主动推送结束后调用。新增物品都由客户端提示过就推进基线，否则留给下一次请求补发文字。</summary>
    public static void Flush(GameSession session)
    {
        if(!Baselines.TryGetValue(session,out var baseline)||Read(session.Snapshot) is not {} current)return;
        lock(baseline)
            if(baseline.Value is {} before&&Gains(before,current).All(row=>baseline.Native.Contains(row.Template)))baseline.Advance(current);
    }

    /// <summary>从整包刷新里取出新增物品的行。新增格的数量合计对不上净增数时不取，避免把换格说成获得。</summary>
    public static byte[]? NativeDelta(Holdings before,Holdings after,byte[] full,IReadOnlySet<uint> announced)
    {
        if(full.Length<3||full[0] is not (0 or 1 or LocalItemRules.PetConsumableLocation))return null;
        byte list=full[0];
        var gains=Gains(before,after).Where(row=>!announced.Contains(row.Template)).ToDictionary(row=>row.Template,row=>row.Count);
        if(gains.Count==0)return null;
        Dictionary<ushort,(uint Template,long Count)> Slots(Holdings value)=>Places(value).Where(row=>row.Location==list)
            .GroupBy(row=>row.Slot).ToDictionary(g=>g.Key,g=>(g.First().Template,g.First().Count));
        var old=Slots(before);var now=Slots(after);
        var added=new List<(uint Template,long Count,byte[] Raw)>();
        // 普通背包和装扮栏多一个扩充格数。
        foreach(var row in Rows(full,list==LocalItemRules.PetConsumableLocation?3:5))
        {
            if(!gains.ContainsKey(row.Template)||!now.TryGetValue(row.Slot,out var held)||held.Template!=row.Template)continue;
            long grown=held.Count-(old.TryGetValue(row.Slot,out var prior)&&prior.Template==row.Template?prior.Count:0);
            if(grown>0)added.Add((row.Template,grown,row.Raw));
        }
        var rows=added.GroupBy(row=>row.Template).Where(g=>g.Sum(row=>row.Count)==gains[g.Key]).SelectMany(g=>g).ToArray();
        if(rows.Length==0)return null;
        var writer=new PacketWriter().U8(list).U16(checked((ushort)rows.Length));
        foreach(var row in rows)writer.Raw(row.Raw);
        return writer.Bytes();
    }

    // 装扮行在核心字段后还有徽章孔、染色两段变长数据和一个 U32 外观选项。
    private static IEnumerable<(ushort Slot,uint Template,uint Count,byte[] Raw)> Rows(byte[] body,int offset)
    {
        while(offset+ItemCore.Width<=body.Length)
        {
            int end=offset+ItemCore.Width;
            if(body[0]==1)
            {
                for(int block=0;block<2;block++)
                {
                    if(end+4>body.Length)yield break;
                    uint length=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(end));
                    if(length>body.Length-end-4)yield break;
                    end+=4+(int)length;
                }
                end+=4;if(end>body.Length)yield break;
            }
            yield return (BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset)),BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+2)),
                BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+6)),body[offset..end]);
            offset=end;
        }
    }

    /// <summary>0/14 行新建物品或增加数量时，客户端自带“获得”提示；0/13 整包刷新没有。</summary>
    public static HashSet<uint> Announced(Holdings before,IEnumerable<byte[]> deltas)
    {
        var bag=new Dictionary<(byte,ushort),(uint Template,long Count)>();
        foreach(var row in Places(before))bag[(row.Location,row.Slot)]=(row.Template,row.Count);
        var result=new HashSet<uint>();
        foreach(byte[] body in deltas)
        {
            if(body.Length<3||body[0] is not (0 or 1 or LocalItemRules.PetConsumableLocation))continue;
            byte list=body[0];
            foreach(var (slot,template,count,_) in Rows(body,3))
            {
                // 普通背包 0、1 号行是金币和复活币。
                if(list==0&&slot<2)continue;
                if(template==uint.MaxValue){bag.Remove((list,slot));continue;}
                // 装备、装扮和宠物行的数量位置存的是品质或编号，同一格同一件不算新增。
                bool stackable=list==0?slot>64:list==LocalItemRules.PetConsumableLocation&&slot>=LocalItemRules.FirstPetConsumableSlot;
                if(!bag.TryGetValue((list,slot),out var old)||old.Template!=template||stackable&&count>old.Count)result.Add(template);
                bag[(list,slot)]=(template,count);
            }
        }
        return result;
    }

    private static bool ClientAnnounces(WirePacket packet,RouteResult result)=>packet.Class==1&&(packet.Opcode==PickupOpcode
        ||packet.Opcode==BoxOpcode&&result.Outcome is "LocalTalismanApplied" or "LocalLotteryOpened");

    /// <summary>未进城时返回空，基线保持不变。</summary>
    public static Holdings? Read(SessionSnapshot snapshot)
    {
        if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} character} account
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||assets.CharacterId!=character.Id
            ||assets.Owner!=account.OwnerGuid||assets.Epoch!=account.Epoch)return null;
        var stones=snapshot.Get<LocalTalismanState>();
        return new(assets.Owner,assets.Epoch,assets.CharacterId,assets.Items,assets.Weapons,character.Gameplay.SpecialAssets.Items,
            stones is not null&&stones.Current(account)?stones.Rows:null){StoredTitles=character.Gameplay.StoredTitles};
    }

    /// <summary>整理、穿脱、拆分和存取仓库的总数不变，不算获得。</summary>
    public static IReadOnlyList<(uint Template,long Count,string Tab)> Gains(Holdings before,Holdings after)
    {
        if(!before.SameOwner(after)||before.SameRows(after))return [];
        var delta=new Dictionary<uint,long>();
        void Add(uint template,long count)=>delta[template]=delta.GetValueOrDefault(template)+count;
        void Rows(Holdings value,int sign)
        {
            foreach(var row in value.Items)Add(row.Template.TemplateId,sign*(long)row.Count);
            foreach(var row in value.StoredTitles.Values)Add(row.Template.TemplateId,sign*(long)row.Count);
            foreach(var row in value.Weapons)Add(row.Weapon.TemplateId,sign);
            foreach(var row in value.Special)Add(row.Template.TemplateId,sign);
        }
        Rows(after,1);Rows(before,-1);
        // 护石和符文首次载入时没有可比较的旧值。
        if(before.Talismans is {} old&&after.Talismans is {} now)
        {
            foreach(var row in now)Add(row.Template,1);
            foreach(var row in old)Add(row.Template,-1);
        }
        if(!delta.Values.Any(count=>count>0))return [];
        var previous=Places(before).GroupBy(row=>(row.Template,row.Location,row.Slot)).ToDictionary(g=>g.Key,g=>g.Sum(row=>row.Count));
        var tabs=new Dictionary<uint,string>();
        foreach(var row in Places(after).Where(row=>row.Count>previous.GetValueOrDefault((row.Template,row.Location,row.Slot))))
            tabs.TryAdd(row.Template,Tab(row.Location,row.Slot));
        return delta.Where(row=>row.Value>0).Select(row=>(row.Key,row.Value,tabs.GetValueOrDefault(row.Key,"背包"))).ToArray();
    }
    private static IEnumerable<(uint Template,byte Location,ushort Slot,long Count)> Places(Holdings value)
    {
        foreach(var row in value.Items)yield return (row.Template.TemplateId,row.Location,row.Slot,row.Count);
        foreach(var row in value.Weapons)yield return (row.Weapon.TemplateId,row.Location,row.Slot,1);
        foreach(var row in value.Special)yield return (row.Template.TemplateId,row.Location,row.Slot,1);
        foreach(var row in value.Talismans??[])yield return (row.Template,row.List,row.Slot,1);
    }

    /// <summary>按实际落位的容器和格子显示，叠加到快捷栏时不能说成消耗品栏。</summary>
    public static string Tab(byte location,ushort slot)=>location switch
    {
        0=>slot switch
        {
            1=>"复活币",>=3 and <=8=>"快捷栏",>=9 and <=64=>"装备栏",>=65 and <=120=>"消耗品栏",>=121 and <=176=>"材料栏",
            >=177 and <=232=>"任务栏",>=233 and <=288=>"副职业栏",>=289 and <=360=>"徽章栏",>=363 and <=368=>"小晶块仓库",_=>"背包"
        },
        1=>"装扮栏",LocalItemRules.PetConsumableLocation=>slot>=LocalItemRules.FirstPetConsumableSlot?"宠物栏的消耗品页":"宠物栏",
        LocalMedalInventory.Location=>"勋章栏",LocalItemRules.CommonInventoryLocation=>"账号共用材料栏",
        46=>slot>=LocalTalismanRow.FirstRune?"符文栏":"护石栏",_=>"背包"
    };

    public static IEnumerable<string> Lines(IReadOnlyList<(uint Template,long Count,string Tab)> gains,Func<uint,string?> itemName,string? source=null)
    {
        string head=string.IsNullOrWhiteSpace(source)?"":source+" · ";
        if(gains.Count==1)
        {
            yield return $"{head}{Name(gains[0].Template,itemName)} ×{gains[0].Count} 已放入{gains[0].Tab}";
            yield break;
        }
        foreach(var group in gains.GroupBy(row=>row.Tab))
        {
            string prefix=$"{head}已放入{group.Key}  ",line=prefix;
            foreach(var (template,count,_) in group)
            {
                string entry=$"{Name(template,itemName)} ×{count}";
                if(line.Length>prefix.Length&&line.Length+entry.Length>LineLength){yield return line;line=prefix;}
                line+=(line.Length==prefix.Length?"":"、")+entry;
            }
            yield return line;
        }
    }

    private static string Name(uint template,Func<uint,string?> itemName)
    {
        string? name;
        // 物品已经入包，名称读取失败不能让请求失败。
        try{name=itemName(template);}
        catch(Exception ex) when(ex is InvalidDataException or IOException or KeyNotFoundException){name=null;}
        if(string.IsNullOrWhiteSpace(name)||name.Length>60)return "物品 "+template;
        try{_=LocalServerNoticePackets.SystemLine(name);return name;}
        catch(ProtocolException){return "物品 "+template;}
    }
}
