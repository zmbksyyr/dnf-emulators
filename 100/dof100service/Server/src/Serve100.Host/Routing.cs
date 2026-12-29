using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record RouteResult(string Outcome, string? Detail = null);
public sealed record RouteContext(GameSession Session, Func<byte[], CancellationToken, ValueTask> SendAsync,
    Func<string,string?,ValueTask> RecordResultAsync)
{
    // 只包原始出口一次。with { SendAsync=... } 的暂存、过滤及 N13 转 N14 均在它之前执行。
    public Func<byte[],CancellationToken,ValueTask> SendAsync {get;init;}
        =LocalItemProtectionModule.WithLockReplay(Session,SendAsync);
    public int ChannelId { get; init; } = 19;
    /// <summary>TCP 对端地址；外网中继用它核对 UDP 来源 IP。</summary>
    public System.Net.IPEndPoint? RemoteEndPoint { get; init; }
    public bool NativePartyNotices { get; init; }
    public bool NativeChannelInformation { get; init; }
    public bool NativeTownProfile140 {get;init;}
    // Only this connection's queued C143 can complete the full town bootstrap.
    internal Func<bool>? TownBootstrapQueued {get;init;}
    // 仅绑定本次组队过门或结算请求。由提交成功的处理器在本人投影前调用。
    internal Func<ValueTask>? ForwardPartyTransitionAsync {get;init;}
    internal LocalGuildService? Guilds {get;init;}
    public ILocalPetNameCatalog? PetNames { get; init; }
    public ILocalProficiencyCatalog? Proficiency { get; init; }
    public ILocalSkillCatalog? Skills { get; init; }
    public IReadOnlyDictionary<uint,uint>? CashPurchaseLimits { get; init; }
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? CashPurchasePolicies { get; init; }
    public IReadOnlyDictionary<uint,uint>? CharacterCashPurchaseLimits { get; init; }
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? CharacterCashPurchasePolicies { get; init; }
}
public interface IFrameHandler
{
    ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken);
}
/// <summary>Side-effect-free parse check, used to pick the real length of a block-padded native body.</summary>
public interface IBodyProbe
{
    bool Accepts(WirePacket packet);
}
/// <summary>Probes by game opcode; handlers are often wrapped by decorators, so TcpServer looks here.</summary>
public static class BodyProbes
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<ushort,IBodyProbe> Probes=new();
    public static void Register(ushort opcode,IBodyProbe probe)=>Probes[opcode]=probe;
    public static IBodyProbe? For(ushort opcode)=>Probes.TryGetValue(opcode,out var probe)?probe:null;
}
public sealed class ParseBodyProbe(ParseBodyProbe.ParseBody parse) : IBodyProbe
{
    public delegate void ParseBody(ReadOnlySpan<byte> body);
    public bool Accepts(WirePacket packet)
    {
        try{parse(packet.Body);return true;}
        catch(ProtocolException){return false;}
    }
}
public interface IConnectionLifecycle
{
    ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token);
    ValueTask ClosedAsync(TransportKind transport, GameSession session);
}
public sealed class RouteRegistry
{
    private readonly Dictionary<RouteKey, IFrameHandler> _handlers = [];
    public RouteRegistry(IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> registrations)
    {
        foreach (var route in registrations)
            if (!_handlers.TryAdd(route.Key, route.Value)) throw new InvalidOperationException($"Duplicate route: {route.Key}");
        // 协议盘点用：把实际注册的路由写成清单。
        try
        {
            var path=Environment.GetEnvironmentVariable("SERVE100_ROUTE_DUMP");
            if(!string.IsNullOrEmpty(path))
            {
                File.WriteAllLines(path,_handlers.Keys.Select(k=>$"{k.Transport} {k.Direction} {k.Class}/{k.Opcode}"));
                // 只导出已装配的处理器类型。共用入口还有正文、背包和会话条件，链上出现不代表已执行。
                File.WriteAllLines(path+".handlers.tsv",_handlers.Select(pair=>
                    $"{pair.Key.Transport}\t{pair.Key.Direction}\t{pair.Key.Class}/{pair.Key.Opcode}\t{string.Join(" -> ",Chain(pair.Value))}")
                    .Prepend("Transport\tDirection\tRoute\tHandlers"));
            }
        }
        catch(IOException){}
    }
    private static IEnumerable<string> Chain<T>(T root) where T:class
    {
        var seen=new HashSet<T>(ReferenceEqualityComparer.Instance);
        IEnumerable<string> Walk(T node)
        {
            if(!seen.Add(node))yield break;
            var type=node.GetType();
            yield return type.FullName??type.Name;
            foreach(var field in type.GetFields(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public))
                if(typeof(T).IsAssignableFrom(field.FieldType)&&field.GetValue(node) is T next)
                    foreach(string name in Walk(next))yield return name;
        }
        return Walk(root);
    }
    private static readonly string? ExecutorDump=Environment.GetEnvironmentVariable("SERVE100_ROUTE_DUMP");
    private static int _dumped;
    internal static void DescribeExecutors(ICommandExecutor root)
    {
        if(string.IsNullOrEmpty(ExecutorDump)||Interlocked.Exchange(ref _dumped,1)!=0)return;
        try{File.WriteAllLines(ExecutorDump+".executors.txt",Chain(root));}
        catch(IOException){}
    }
    public bool TryGet(RouteKey key, out IFrameHandler handler) => _handlers.TryGetValue(key, out handler!);
    public static RouteRegistry Foundation(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>>? extensions=null, bool preserveEntryEvidence=true)
    {
        var routes = new List<KeyValuePair<RouteKey,IFrameHandler>>();
        var extra=extensions?.ToArray() ?? [];
        void Game(ushort op, string name, Func<WirePacket, object> parse) => routes.Add(new(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op), new EvidenceOnlyHandler(name,parse)));
        if(preserveEntryEvidence)Game(4,"SelectCharacter",p => RequestParser.Select(p.Body));
        if(!extra.Any(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,19)))
            Game(19,"EquipmentMove",p => RequestParser.Move(p.Body));
        if(!extra.Any(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,16)))
            Game(16,"EnterDungeon",p => RequestParser.Enter(p.Body));
        if(!extra.Any(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,37)))
            Game(37,"LoadComplete",p => { var r=new PacketReader(p.Body); var x=(r.U32(),r.U32());r.End();return x; });
        foreach (var (op,length) in preserveEntryEvidence ? new (ushort,int)[] {(11,32),(9,0),(17,24)} : [])
            routes.Add(new(new(TransportKind.Channel,PacketDirection.ClientToServer,0,op),
                new EvidenceOnlyHandler($"Channel{op}",p => p.Body.Length == length ? p.Body : throw new ProtocolException("Channel request body length mismatch"))));
        routes.AddRange(extra);
        return new(routes);
    }
}
internal sealed class EvidenceOnlyHandler(string name, Func<WirePacket,object> parse) : IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken)
    {
        _ = parse(packet); // Protocol DTO is adapted to a foundation observation, never a gameplay command.
        await context.Session.SubmitAsync(new ObserveFrameCommand(name),cancellationToken);
        return new("PENDING", "Evidence parsed; gameplay is not implemented; no reply sent");
    }
}
