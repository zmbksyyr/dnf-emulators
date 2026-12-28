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
/// 内辅和秒杀插件的本机入口：一键拾取、出售、分解、顺图和清房。只服务本机登录的角色，物品、价格和房间全部由服务端决定，
/// 仍走原有命令、规则和存档事务。请求一行“动作 [品质掩码]”，回复一行“ok|warn 制表符 提示文字”。
/// </summary>
public sealed class LocalShortcutService(Func<IEnumerable<GameSession>> sessions,Func<GameSession,RouteContext?> route,
    Func<ushort,IFrameHandler?> handler,ILocalCommerceCatalog commerce,Func<uint,int?> rarity,
    ILogger<LocalShortcutService> log,Func<bool>? enabled=null,string pipeName=LocalShortcutService.PipeName,ILocalQuestCatalog? quests=null) : BackgroundService
{
    public const string PipeName="Serve100.Shortcut";
    private const int MaximumRequest=64;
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
        int mask=0;
        if(parts.Length is 0 or >2||parts.Length==2&&(!int.TryParse(parts[1],out mask)||mask is <0 or >255))return Warn("插件请求格式不对，请更新插件。");
        if(enabled?.Invoke()==false)return Warn("内辅已在 GM 工具里关闭。");
        // 这里的后台服务不在会话自己的异步上下文里：LocalAccountContext.Current 是空的，
        // 必须显式用快照自己的账号（其他 GM 操作入口同样用三个参数的 Owns）。
        var online=sessions().Where(s=>s.Snapshot.Active&&s.Snapshot.Get<LocalAccountSnapshot>() is {Selected.Gameplay.Initialized:true} a
                &&LocalEntryRules.Owns(a,s.Id,a.Account))
            .Select(s=>(Session:s,Context:route(s)))
            .Where(x=>x.Context?.RemoteEndPoint is {} peer&&IPAddress.IsLoopback(peer.Address.IsIPv4MappedToIPv6?peer.Address.MapToIPv4():peer.Address))
            .ToArray();
        if(online.Length==0)return Warn("没有找到本机登录的角色，请等角色载入后再按。");
        if(online.Length>1)return Warn("本机同时登录了多个角色，无法确定操作哪一个。");
        var (session,context)=online[0];
        // 后面的处理有的会按当前账号读存档，整段都放在这个角色的账号下执行。
        using var scope=LocalAccountContext.Use(session.Account);
        return parts[0] switch
        {
            "pickup"=>await PickupAsync(session,context!,token),
            "sell"=>await GearAsync(session,context!,mask,false,token),
            "disjoint"=>await GearAsync(session,context!,mask,true,token),
            "left"=>await MoveAsync(session,context!,-1,0,token),
            "right"=>await MoveAsync(session,context!,1,0,token),
            "up"=>await MoveAsync(session,context!,0,-1,token),
            "down"=>await MoveAsync(session,context!,0,1,token),
            "clear"=>await ClearAsync(session,context!,token),
            _=>Warn("插件请求了未知动作，请更新插件。")
        };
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
        string text=$"拾取物品 {items} 个，金币 {gold}。";
        if(left!=0)return Warn(text+$"还有 {left} 份没捡起来，请检查背包空间。");
        return items+gold>0?new(true,text):Warn("当前房间的掉落已被拾取。");
    }

    private async Task<Reply> GearAsync(GameSession session,RouteContext context,int mask,bool disjoint,CancellationToken token)
    {
        string verb=disjoint?"分解":"出售";
        if(mask==0)return Warn($"还没有选择要{verb}的品质，请先在内辅里设置。");
        var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {} account||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account)
            ||!LocalDungeonCommerceRules.CanManageBag(account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>()))
            return Warn($"请等城镇或副本房间加载完成，角色存活时再{verb}。");
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),token);
        int unsupported=0,locked=0;
        var picked=LocalItemRules.All(assets)
            .Where(row=>row.Location==0&&row.Slot is >=9 and <=64&&row.Template.Kind!=LocalItemKind.Stackable)
            .Where(row=>rarity(row.Template.TemplateId) is >=0 and <=7 and var grade&&(mask&1<<grade)!=0)
            .Where(row=>{
                if(disjoint&&(row.Attributes.Locked||row.Attributes.NativeSortLocked))locked++;
                return LocalSelfLoopRules.Untouched(row);
            })
            .Where(row=>{bool ok=Supported(row,disjoint);if(!ok)unsupported++;return ok;})
            .OrderBy(row=>row.Slot).ToArray();
        ValueTask LockedMessage()=>Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("目前无法分解"));
        if(picked.Length==0&&locked!=0)
        {
            await LockedMessage();
            return Warn($"已跳过 {locked} 件锁定装备，目前无法分解。");
        }
        if(picked.Length==0)return Warn(unsupported==0?$"背包里没有符合所选品质的可{verb}装备。":$"符合品质的 {unsupported} 件装备暂不支持{verb}。");
        LocalCommerceCommand command=disjoint
            ?new LocalDisassembleCommand(0,0,ushort.MaxValue,0,picked.Select(r=>r.Slot).ToImmutableArray()){Shortcut=Guid.NewGuid()}
            :new LocalSellCommand(0,0,0,picked.Select(r=>new LocalSaleInput(0,r.Slot,1)).ToImmutableArray()){Shortcut=Guid.NewGuid()};
        await LocalRevivalModule.ProjectionGate(session).WaitAsync(token);
        try
        {
            // 挑选之后背包可能刚好变了；版本不一致就放弃，绝不按旧格子号处理别的装备。
            if(session.Snapshot.Get<LocalAssetsSnapshot>() is not {} current||current.Revision!=assets.Revision)return Warn("背包刚刚发生变化，请重新按键。");
            var outcome=(await session.SubmitAsync(command with {ExpectedRevision=assets.Revision},token)).Outcome as LocalCommerceOutcome
                ??throw new InvalidDataException("Shortcut commerce omitted its result");
            if(outcome.Result is not (LocalCommerceStatus.Sold or LocalCommerceStatus.Disassembled)||outcome.Assets is not {} after)
            {
                log.LogWarning("ShortcutGearRejected {Action} {Result} {Reason}",verb,outcome.Result,outcome.Reason);
                return Warn($"{verb}没有完成，装备没有变化。请检查背包空间和金币上限。");
            }
            // 与 NPC 分解相同：先发实际成交的来源和产物，再替换背包。不能用 N13 刷新代替分解结果。
            if(command is LocalDisassembleCommand dis)
            {
                var body=LocalCommercePackets.Disassembled(dis.List,dis.Tool,dis.Slots,outcome.Grants.Select(g=>(g.Slot,g.TemplateId,g.Granted)).ToArray());
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,26,0,body),token);
            }
            await Notice(13,LocalAssetsModule.BagPacket(after));
            await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)after.Gold),[]));
            await LocalItemProtectionModule.ReplayLocksAsync(context,0,after,token);
            if(locked!=0)await LockedMessage();
            log.LogInformation("ShortcutGear {Action} {Items}",verb,string.Join(',',picked.Select(r=>$"{r.Slot}:{r.Template.TemplateId}")));
            string tail=unsupported==0?"":$"另有 {unsupported} 件暂不支持{verb}。";
            if(locked!=0)tail+=$"已跳过 {locked} 件锁定装备。";
            return new(true,(disjoint?$"分解了 {picked.Length} 件装备，获得材料 {(outcome.Grants.IsDefault?0:outcome.Grants.Sum(g=>(long)g.Granted))} 个。"
                :$"出售了 {picked.Length} 件装备，获得 {after.Gold-assets.Gold} 金币。")+tail);
        }
        finally{LocalRevivalModule.ProjectionGate(session).Release();}
    }
    private bool Supported(LocalItemAsset row,bool disjoint)
    {
        try
        {
            if(disjoint)return !row.Attributes.DisjointRestricted&&row.Attributes.Amalgamation==0&&commerce.DisassemblyRewards(row.Template.TemplateId).Count>0;
            _=commerce.SalePrice(row.Template.TemplateId); // 零价也可出售，明确禁售时目录会拒绝。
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
        await LocalRevivalModule.ProjectionGate(session).WaitAsync(token);
        try
        {
            if(Playing(session) is not {} run)return Warn("请在副本房间加载完成且角色存活时使用。");
            var dungeon=run.Definition!;var room=run.Room??dungeon.Start;
            if(run.DungeonCleared)return Warn("已经通关，不能继续过图。");
            // 团本、组队、深渊派对、塔类和有剧情层的房间必须走原来的出口。
            if(LocalRaid.IsGate(run.Gate)||run.Gate is LocalTutorialRules.Gate or LocalAbaddonRules.Gate||run.PartyMemberCount>1
                ||LocalOculusCommerceRules.IsDungeon(run)||dungeon.Tournament is not null||dungeon.SpiritHeaven is not null||dungeon.Abaddon
                ||session.Snapshot.Get<LocalChannelState>() is {} channel&&LocalRaid.IsLobby(channel.Kind)
                ||run.InCinematicLayer||room.CinematicLayer is not null)return Warn("这里需要走原来的出口。");
            if(!LocalDungeonCombatRules.RoomCleared(run,room))return Warn("请先清完当前房间的怪物。");
            int x=room.X+dx,y=room.Y+dy;
            if(x is <0 or >255||y is <0 or >255)return Warn("这个方向没有出口。");
            LocalDungeonRoom target;
            try{target=LocalDungeonNavigation.Destination(run,(byte)x,(byte)y);}
            catch(InvalidDataException){return Warn("这个方向没有出口。");}
            if(target.CinematicLayer is not null)return Warn("这里需要走原来的出口。");
            var result=await session.SubmitAsync(new LocalDungeonMoveCommand((byte)x,(byte)y){ExpectedRoom=(run.RunId,room.MapId,room.X,room.Y)},token);
            if(result.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.RoomStarted} moved)
                return Warn("过图没有完成，请走原来的出口。");
            await LocalDungeonFlow.SendRoomAsync(moved,context,0,token);
            log.LogInformation("ShortcutMove {Run} {Dungeon} {FromX},{FromY} {X},{Y}",run.RunId,dungeon.Id,room.X,room.Y,x,y);
            return new(true,"");
        }
        finally{LocalRevivalModule.ProjectionGate(session).Release();}
    }
}
