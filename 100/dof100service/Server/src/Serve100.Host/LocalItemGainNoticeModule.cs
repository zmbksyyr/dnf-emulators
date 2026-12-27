using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>物品入包后在聊天栏发“获得”提示。按已提交库存的数量差计算，不区分商店、邮件、礼盒、任务等来源。</summary>
public static class LocalItemGainNoticeModule
{
    // 地面拾取由 0/39 触发客户端自带提示，只推进基线，不再发文字。
    private const ushort PickupOpcode=43;
    // ACK27 成功时客户端插入产物并自带“获得[名称]1个”；失败时没有。
    private const ushort BoxOpcode=27;
    private const int LineLength=52;

    public sealed record Holdings(Guid Owner,long Epoch,int Character,ImmutableArray<LocalItemAsset> Items,
        ImmutableArray<LocalWeaponAsset> Weapons,ImmutableArray<LocalSpecialAsset> Special,ImmutableArray<LocalTalismanRow>? Talismans)
    {
        public bool SameOwner(Holdings other)=>Owner==other.Owner&&Epoch==other.Epoch&&Character==other.Character;
        public bool SameRows(Holdings other)=>Items==other.Items&&Weapons==other.Weapons&&Special==other.Special
            &&Nullable.Equals(Talismans,other.Talismans);
    }
    private sealed class Baseline{public Holdings? Value;}

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Func<uint,string?> itemName)
    {
        // 基线跟随会话。交易对方、网页 GM 等在请求之外入包的物品，由下一次请求补发。
        var baselines=new ConditionalWeakTable<GameSession,Baseline>();
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(route.Value,baselines,itemName)):route;
    }

    private sealed class Handler(IFrameHandler inner,ConditionalWeakTable<GameSession,Baseline> baselines,Func<uint,string?> itemName):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(Read(context.Session.Snapshot) is not {} current)return result;
            var baseline=baselines.GetOrCreateValue(context.Session);
            Holdings? before;
            lock(baseline){before=baseline.Value;baseline.Value=current;}
            if(before is null||ClientAnnounces(packet,result))return result;
            foreach(string line in Lines(Gains(before,current),itemName))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                    packet.Sequence,LocalServerNoticePackets.SystemLine(line)),token);
            return result;
        }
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
            stones is not null&&stones.Current(account)?stones.Rows:null);
    }

    /// <summary>整理、穿脱、拆分和存取仓库的总数不变，不算获得。</summary>
    public static IReadOnlyList<(uint Template,long Count)> Gains(Holdings before,Holdings after)
    {
        if(!before.SameOwner(after)||before.SameRows(after))return [];
        var delta=new Dictionary<uint,long>();
        void Add(uint template,long count)=>delta[template]=delta.GetValueOrDefault(template)+count;
        void Rows(Holdings value,int sign)
        {
            foreach(var row in value.Items)Add(row.Template.TemplateId,sign*(long)row.Count);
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
        return delta.Where(row=>row.Value>0).Select(row=>(row.Key,row.Value)).ToArray();
    }

    public static IEnumerable<string> Lines(IReadOnlyList<(uint Template,long Count)> gains,Func<uint,string?> itemName)
    {
        const string prefix="获得 ";
        string line=prefix;
        foreach(var (template,count) in gains)
        {
            string entry=$"[{Name(template,itemName)}] x{count}";
            if(line.Length>prefix.Length&&line.Length+entry.Length>LineLength){yield return line;line=prefix;}
            line+=(line.Length==prefix.Length?"":"、")+entry;
        }
        if(line.Length>prefix.Length)yield return line;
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
