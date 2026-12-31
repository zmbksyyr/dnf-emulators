using System.Collections.Immutable;
using System.IO.Pipes;
using System.Net;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal IEnumerable<GameSession> Sessions=>_sessions.Values;
}

/// <summary>
/// 游戏连接和本机管道共用拾取、出售、分解及顺图。清房仅限本机管道，物品、价格和房间全部由服务端决定，
/// 仍走原有命令、规则和存档事务。请求一行“动作 [装备品质掩码 [宠物装备品质掩码]]”，回复一行“ok|warn 制表符 提示文字”。
/// 请求末尾可带“#编号”，与插件从游戏连接报来的编号对应，多开时据此认角色。
/// </summary>
public sealed class LocalShortcutService(Func<IEnumerable<GameSession>> sessions,Func<GameSession,RouteContext?> route,
    Func<ushort,IFrameHandler?> handler,ILocalCommerceCatalog commerce,Func<uint,int?> rarity,
    ILogger<LocalShortcutService> log,Func<bool>? enabled=null,string pipeName=LocalShortcutService.PipeName,ILocalQuestCatalog? quests=null) : BackgroundService
{
    public const string PipeName="Serve100.Shortcut";
    private const int MaximumRequest=64;
    private sealed class Mark {public uint Value,LastRequest;public bool Running;}
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,Mark> Marks=new();
    /// <summary>插件从自己的游戏连接报来的编号。多开时靠它认出是哪个客户端按的键。</summary>
    internal static void Bind(GameSession session,uint value)=>Volatile.Write(ref Marks.GetOrCreateValue(session).Value,value);
    internal static bool IsLocal(RouteContext? context)=>context?.RemoteEndPoint is {} peer
        &&IPAddress.IsLoopback(peer.Address.IsIPv4MappedToIPv6?peer.Address.MapToIPv4():peer.Address);
    public sealed record Reply(bool Ok,string Text);
    private static Reply Warn(string text)=>new(false,text);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if(!OperatingSystem.IsWindows())return;
        bool busy=false;
        while(!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var pipe=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                busy=false;
                await pipe.WaitForConnectionAsync(stoppingToken);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                string request=await ReadLineAsync(pipe,limit.Token);
                Reply reply;
                try{reply=await RunAsync(request,limit.Token);}
                catch(Exception error) when(!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(error,"ShortcutFailed {Request}",request);
                    reply=Warn("操作没有完成，请先查看背包和当前房间。");
                }
                await pipe.WriteAsync(Encoding.UTF8.GetBytes((reply.Ok?"ok":"warn")+"\t"+reply.Text+"\n"),limit.Token);
                await pipe.FlushAsync(limit.Token);
                // 等客户端读完再断开，否则最后一段回复会丢。
                try{_=await pipe.ReadAtLeastAsync(new byte[1],1,throwOnEndOfStream:false,limit.Token);}catch(IOException){}
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException)
            {
                // 另一个服务端占用同名管道时只记一次，之后静默重试。
                if(!busy)log.LogWarning(error,"ShortcutPipeUnavailable");
                busy=true;
                try{await Task.Delay(1000,stoppingToken);}catch(OperationCanceledException){break;}
            }
        }
    }

    private static async Task<string> ReadLineAsync(Stream stream,CancellationToken token)
    {
        var buffer=new byte[MaximumRequest];
        for(int at=0;at<buffer.Length;)
        {
            int read=await stream.ReadAsync(buffer.AsMemory(at),token);
            if(read==0)break;
            int end=Array.IndexOf(buffer,(byte)'\n',at,read);
            if(end>=0)return Encoding.ASCII.GetString(buffer,0,end).Trim();
            at+=read;
        }
        throw new InvalidDataException("Shortcut request is incomplete");
    }

    public async Task<Reply> RunAsync(string request,CancellationToken token)
    {
        var parts=request.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        uint mark=0;
        if(parts.Length>1&&parts[^1][0]=='#')
        {
            if(!uint.TryParse(parts[^1].AsSpan(1),out mark)||mark==0)return Warn("插件请求格式不对，请更新插件。");
            parts=parts[..^1];
        }
        int mask=0,petMask=0;
        static bool Mask(string text,out int value)=>int.TryParse(text,out value)&&value is >=0 and <=255;
        if(parts.Length is 0 or >3||parts.Length>1&&!Mask(parts[1],out mask)||parts.Length>2&&!Mask(parts[2],out petMask))return Warn("插件请求格式不对，请更新插件。");
        if(enabled?.Invoke()==false)return Warn("内辅已在 GM 工具里关闭。");
        // 这里的后台服务不在会话自己的异步上下文里：LocalAccountContext.Current 是空的，
        // 必须显式用快照自己的账号（其他 GM 操作入口同样用三个参数的 Owns）。
        // 插件报编号走游戏连接，请求走管道，管道可能先到，等一小会儿再下结论。
        (GameSession Session,RouteContext? Context)[] online=[];
        for(int wait=0;;wait++)
        {
            online=sessions().Where(s=>s.Snapshot.Active&&s.Snapshot.Get<LocalAccountSnapshot>() is {Selected.Gameplay.Initialized:true} a
                    &&LocalEntryRules.Owns(a,s.Id,a.Account))
                .Select(s=>(Session:s,Context:route(s)))
                .Where(x=>IsLocal(x.Context))
                .ToArray();
            if(online.Length==0)return Warn("没有找到本机登录的角色，请等角色载入后再按。");
            // 编号对得上就用那个角色；对不上时只有一个角色可选才继续，绝不猜。
            var own=mark==0?[]:online.Where(x=>Marks.TryGetValue(x.Session,out var known)&&Volatile.Read(ref known.Value)==mark).ToArray();
            if(own.Length==1)online=own;
            if(online.Length<=1||mark==0||wait>=20)break;
            await Task.Delay(50,token);
        }
        if(online.Length>1)return Warn("还没有认出这个窗口的角色，请再按一次。");
        var (session,context)=online[0];
        // 后面的处理有的会按当前账号读存档，整段都放在这个角色的账号下执行。
        using var scope=LocalAccountContext.Use(session.Account);
        context=LocalItemGainNoticeModule.Attach(context!);
        if(parts[0]=="clear")
        {
            var cleared=await ClearAsync(session,context,token);
            LocalItemGainNoticeModule.Flush(session);
            return cleared;
        }
        LocalShortcutAction action=parts[0] switch
        {
            "pickup"=>LocalShortcutAction.Pickup,"sell"=>LocalShortcutAction.Sell,"disjoint"=>LocalShortcutAction.Disjoint,
            "left"=>LocalShortcutAction.Left,"right"=>LocalShortcutAction.Right,
            "up"=>LocalShortcutAction.Up,"down"=>LocalShortcutAction.Down,_=>0
        };
        return await RunActionAsync(context,new(0,action,(byte)mask,(byte)petMask),token);
    }

    // 游戏连接已由路由确认当前角色，直接使用它的发送口。只有本机管道没有请求号。
    internal async Task<Reply> RunActionAsync(RouteContext context,LocalShortcutRequest request,CancellationToken token)
    {
        var session=context.Session;
        var mark=Marks.GetOrCreateValue(session);
        lock(mark)
        {
            if(request.Id!=0)
            {
                if(request.Id<=mark.LastRequest)return Warn("请勿重复提交同一次操作。");
                mark.LastRequest=request.Id;
            }
            if(mark.Running)return Warn("上一次内辅操作还未完成。");
            mark.Running=true;
        }
        try
        {
            var reply=request.Action switch
            {
                LocalShortcutAction.Pickup=>await PickupAsync(session,context,token),
                LocalShortcutAction.Sell=>await GearAsync(session,context,request.Mask,request.PetMask,false,token),
                LocalShortcutAction.Disjoint=>await GearAsync(session,context,request.Mask,request.PetMask,true,token),
                LocalShortcutAction.Left=>await MoveAsync(session,context,-1,0,token),
                LocalShortcutAction.Right=>await MoveAsync(session,context,1,0,token),
                LocalShortcutAction.Up=>await MoveAsync(session,context,0,-1,token),
                LocalShortcutAction.Down=>await MoveAsync(session,context,0,1,token),
                _=>Warn("插件请求了未知动作，请更新插件。")
            };
            // 拾取由客户端自己打印；其余没有原生提示的入包留给下一次请求补发。
            if(request.Action==LocalShortcutAction.Pickup)LocalItemGainNoticeModule.Settle(session);
            else LocalItemGainNoticeModule.Flush(session);
            return reply;
        }
        finally{lock(mark)mark.Running=false;}
    }

    private static LocalDungeonState? Playing(GameSession session)
        =>session.Snapshot.Get<LocalAccountSnapshot>() is {} account&&session.Snapshot.Get<LocalDungeonState>() is
            {Phase:LocalDungeonPhase.Ready,Definition:not null,Death:null} run&&run.Current(account)?run:null;

    private async Task<Reply> PickupAsync(GameSession session,RouteContext context,CancellationToken token)
    {
        if(Playing(session) is not {} run)return Warn("请在副本房间加载完成且角色存活时使用。");
        var room=run.Scene!;
        var drops=run.GroundDrops.Values.Where(d=>d.RoomX==room.X&&d.RoomY==room.Y).OrderBy(d=>d.ObjectKey).ToArray();
        if(drops.Length==0)return Warn("当前房间没有可拾取的掉落。");
        var pickup=handler(43)??throw new InvalidOperationException("Pickup route is not registered");
        long items=0,gold=0;int left=0;
        foreach(var drop in drops)
        {
            if(Playing(session) is not {} now||now.RunId!=run.RunId||now.Scene!=room)
                return Warn($"房间已切换或角色已倒地，已拾取物品 {items} 个，金币 {gold}。");
            if(!now.GroundDrops.ContainsKey(drop.ObjectKey))continue; // 角色自己刚捡走
            var body=new PacketWriter(20).U32(drop.ObjectKey).Raw(new byte[16]).Bytes();
            var result=await pickup.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,43,0,false,body,body),context,token);
            // 角色手动拾取与内辅可能同时到达，按 C43 实际回执计数，不把重放和换房移除算作成功。
            if(result.Outcome=="LocalDungeonPickupReplay")continue;
            if(result.Outcome!="LocalDungeonPickupAccepted"){left++;continue;}
            if(drop.Reward.IsGold)gold+=drop.Reward.Gold;else items+=drop.Reward.ItemCount;
        }
        log.LogInformation("ShortcutPickup {Run} {Items} {Gold} {Left}",run.RunId,items,gold,left);
        if(left!=0)return Warn($"还有 {left} 份没捡起来，请检查背包空间。");
        return items+gold>0?new(true,""):Warn("当前房间的掉落已被拾取。");
    }

    private async Task<Reply> GearAsync(GameSession session,RouteContext context,int mask,int petMask,bool disjoint,CancellationToken token)
    {
        string verb=disjoint?"分解":"出售";
        if((mask|petMask)==0)return Warn($"还没有选择要{verb}的品质，请先在内辅里设置。");
        var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account)
            ||!LocalDungeonCommerceRules.CanManageBag(account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>()))
            return Warn($"请等城镇或副本房间加载完成，角色存活时再{verb}。");
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),token);
        int unsupported=0,locked=0;
        bool Wanted(uint template,int grades)=>rarity(template) is >=0 and <=7 and var grade&&(grades&1<<grade)!=0;
        bool Counted(bool ok){if(!ok)unsupported++;return ok;}
        var picked=LocalItemRules.All(assets)
            .Where(row=>row.Location==0&&row.Slot is >=9 and <=64&&row.Template.Kind!=LocalItemKind.Stackable&&Wanted(row.Template.TemplateId,mask))
            .Where(row=>{
                if(disjoint&&(row.Attributes.Locked||row.Attributes.NativeSortLocked))locked++;
                return LocalSelfLoopRules.Untouched(row);
            })
            .Where(row=>Counted(Supported(row.Template.TemplateId,row.Attributes,disjoint)))
            .Select(row=>(List:(byte)0,row.Slot,row.Template.TemplateId))
            .Concat(character.Gameplay.SpecialAssets.Items
                .Where(row=>row.Location==LocalPetArtifactTrade.List&&row.Template.Kind==LocalSpecialItemKind.PetArtifact&&Wanted(row.Template.TemplateId,petMask))
                .Where(row=>{
                    if(disjoint&&(row.Attributes.Locked||row.Attributes.NativeSortLocked))locked++;
                    return LocalPetArtifactTrade.Untouched(row);
                })
                .Where(row=>Counted(Supported(row.Template.TemplateId,row.Attributes,disjoint)))
                .Select(row=>(List:LocalPetArtifactTrade.List,row.Slot,row.Template.TemplateId)))
            .OrderBy(row=>row.List).ThenBy(row=>row.Slot).ToArray();
        ValueTask LockedMessage()=>Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("目前无法分解"));
        if(picked.Length==0&&locked!=0)
        {
            await LockedMessage();
            return Warn($"已跳过 {locked} 件锁定装备，目前无法分解。");
        }
        if(picked.Length==0)return Warn(unsupported==0?$"背包里没有符合所选品质的可{verb}装备。":$"符合品质的 {unsupported} 件装备暂不支持{verb}。");
        // 出售可以一批卖完；分解一批只认一个栏，宠物装备另走一批。
        LocalCommerceCommand[] commands=disjoint
            ?[..picked.GroupBy(row=>row.List).SelectMany(list=>list.Chunk(56).Select(rows=>new LocalDisassembleCommand(0,list.Key,ushort.MaxValue,0,rows.Select(r=>r.Slot).ToImmutableArray()){Shortcut=Guid.NewGuid()}))]
            :[new LocalSellCommand(0,0,0,picked.Select(r=>new LocalSaleInput(r.List,r.Slot,1)).ToImmutableArray()){Shortcut=Guid.NewGuid()}];
        await LocalRevivalModule.ProjectionGate(session).WaitAsync(token);
        try
        {
            // 挑选之后背包可能刚好变了；版本不一致就放弃，绝不按旧格子号处理别的装备。
            if(session.Snapshot.Get<LocalAssetsSnapshot>() is not {} current||current.Revision!=assets.Revision)return Warn("背包刚刚发生变化，请重新按键。");
            var after=assets;int done=0;bool stopped=false;
            foreach(var command in commands)
            {
                var outcome=(await session.SubmitAsync(command with {ExpectedRevision=after.Revision},token)).Outcome as LocalCommerceOutcome
                    ??throw new InvalidDataException("Shortcut commerce omitted its result");
                if(outcome.Result is not (LocalCommerceStatus.Sold or LocalCommerceStatus.Disassembled)||outcome.Assets is not {} next)
                {
                    log.LogWarning("ShortcutGearRejected {Action} {Result} {Reason}",verb,outcome.Result,outcome.Reason);
                    stopped=true;break;
                }
                after=next;
                if(command is LocalDisassembleCommand dis)
                {
                    done+=dis.Slots.Length;
                    // 与 NPC 分解相同：先发实际成交的来源和产物，再替换背包。不能用 N13 刷新代替分解结果。宠物栏不走这个回执，直接刷新。
                    if(dis.List==0)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,26,0,
                        LocalCommercePackets.Disassembled(dis.List,dis.Tool,dis.Slots,outcome.Grants.Select(g=>(g.Slot,g.TemplateId,g.Granted)).ToArray())),token);
                }
                else done=picked.Length;
            }
            if(done==0)return Warn($"{verb}没有完成，装备没有变化。请检查背包空间和金币上限。");
            await Notice(13,LocalAssetsModule.BagPacket(after));
            if(picked.Any(row=>row.List==LocalPetArtifactTrade.List))
                await Notice(13,LocalSpecialAssetsModule.PetBagPacket(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!,after));
            await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)after.Gold),[]));
            if(locked!=0)await LockedMessage();
            log.LogInformation("ShortcutGear {Action} {Items}",verb,string.Join(',',picked.Take(done).Select(r=>$"{r.List}/{r.Slot}:{r.TemplateId}")));
            string tail=unsupported==0?"":$"另有 {unsupported} 件暂不支持{verb}。";
            if(locked!=0)tail+=$"已跳过 {locked} 件锁定装备。";
            if(stopped)tail+=$"还有 {picked.Length-done} 件没有{verb}，请检查背包空间。";
            // 分解所得由客户端逐条打印“获得[…]”，这里只补充没处理完的说明。
            return new(!stopped,(disjoint?"":$"出售了 {done} 件装备，获得 {after.Gold-assets.Gold} 金币。")+tail);
        }
        finally{LocalRevivalModule.ProjectionGate(session).Release();}
    }
    private bool Supported(uint template,LocalItemAttributes attributes,bool disjoint)
    {
        try
        {
            if(disjoint)return !attributes.DisjointRestricted&&attributes.Amalgamation==0&&commerce.DisassemblyRewards(template).Count>0;
            _=commerce.SalePrice(template); // 零价也可出售，明确禁售时目录会拒绝。
            return true;
        }
        catch(InvalidDataException){return false;}
    }

    /// <summary>清掉服务端认为还活着的怪：走网页 GM 的清怪命令，死亡由服务端提交并通知客户端，所以能开门、能结算；有普通掉落，没有觉醒材料等专属掉落。</summary>
    private async Task<Reply> ClearAsync(GameSession session,RouteContext context,CancellationToken token)
    {
        await LocalRevivalModule.ProjectionGate(session).WaitAsync(token);
        try
        {
            if(Playing(session) is not {} run)return Warn("请在副本房间加载完成且角色存活时使用。");
            if(run.DungeonCleared)return new(true,"已经通关。");
            if((await session.SubmitAsync(new LocalGmWebCommand(new LocalGmKillPlanCommand()),token)).Outcome is not LocalGmOutcome plan)
                return Warn("清怪没有完成，请再试一次。");
            if(plan.Result!=LocalGmStatus.KillPlanned)return Warn(plan.Reason??"这里不能清怪。");
            int killed=0;string? refused=null;
            foreach(ushort actor in plan.KillActors)
            {
                var outcome=(await session.SubmitAsync(new LocalGmWebCommand(new LocalGmKillActorCommand(plan.KillRunId,actor)),token)).Outcome;
                if(outcome is not LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted} combat)
                {
                    refused=(outcome as LocalGmOutcome)?.Reason??(outcome as LocalDungeonCombatOutcome)?.Reason??"服务端拒绝";
                    break;
                }
                await LocalDungeonCombatModule.ProjectDeathAsync(combat,quests!,context,0,token);
                killed++;
                if(combat.DungeonClearCommitted)break;
            }
            log.LogInformation("ShortcutClear {Run} {Killed}/{Planned} {Refused}",run.RunId,killed,plan.KillActors.Length,refused);
            return refused is null?new(true,killed==0?"当前房间已清完。":$"当前房间已清完，其中 {killed} 只由服务端清除。")
                :Warn($"服务端清除了 {killed} 只后停下：{refused}");
        }
        finally{LocalRevivalModule.ProjectionGate(session).Release();}
    }

    private async Task<Reply> MoveAsync(GameSession session,RouteContext context,int dx,int dy,CancellationToken token)
    {
        if(Playing(session) is not {} run)return Warn("请在副本房间加载完成且角色存活时使用。");
        var dungeon=run.Definition!;var room=run.Room??dungeon.Start;
        if(run.DungeonCleared)return Warn("已经通关，不能继续过图。");
        // 团本、塔类等不按房间出口移动的副本必须走原来的出口。
        if(LocalRaid.IsGate(run.Gate)||run.Gate is LocalTutorialRules.Gate or LocalAbaddonRules.Gate
            ||LocalOculusCommerceRules.IsDungeon(run)||dungeon.Tournament is not null||dungeon.SpiritHeaven is not null||dungeon.Abaddon
            ||session.Snapshot.Get<LocalChannelState>() is {} channel&&LocalRaid.IsLobby(channel.Kind))return Warn("这里需要走原来的出口。");
        if(!LocalDungeonCombatRules.RoomCleared(run,room))return Warn("请先清完当前房间的怪物。");
        int x=room.X+dx,y=room.Y+dy;
        if(x is <0 or >255||y is <0 or >255)return Warn("这个方向没有出口。");
        try{_=LocalDungeonNavigation.Destination(run,(byte)x,(byte)y);}
        catch(InvalidDataException){return Warn("这个方向没有出口。");}
        // 走角色自己过门的完整处理链：剧情条件、演出层和疲劳照常核对，组队时由它带全队一起过图。
        // 处理链自己持有投影锁，这里不能先占用。
        var move=handler(45)??throw new InvalidOperationException("Room move route is not registered");
        var body=new byte[64];body[0]=(byte)x;body[1]=(byte)y;
        var result=await move.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,45,0,false,body,body),context,token);
        log.LogInformation("ShortcutMove {Run} {Dungeon} {FromX},{FromY} {X},{Y} {Party} {Outcome} {Detail}",
            run.RunId,dungeon.Id,room.X,room.Y,x,y,run.PartyMemberCount,result.Outcome,result.Detail);
        return result.Outcome=="LocalDungeonRoomStarted"?new(true,""):Warn("过图没有完成，请走原来的出口。");
    }
}
