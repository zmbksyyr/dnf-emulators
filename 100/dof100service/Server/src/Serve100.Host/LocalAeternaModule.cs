using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAeternaModule
{
    /// <summary>一名角色在永恒大陆的现场。处理线程和连接时钟都会改它，修改时锁住自身。</summary>
    private sealed class View(long epoch,ushort character)
    {
        public readonly long Epoch=epoch;
        public readonly ushort Character=character;
        public LocalAeternaField? Field;
        public LocalAeternaProgress? Progress;
        public int HardUntil;
        public bool FacesSent;
        public long Sampled=Environment.TickCount64;
        public (int Slot,int Value,long Time) Catalyst;
        public bool Matches(LocalAccountSnapshot account)=>account.Selected?.Id==Character&&account.Epoch==Epoch;
    }
    private const int SampleMilliseconds=30000;
    private static readonly ConditionalWeakTable<GameSession,View> Views=new();

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalDungeonCatalog catalog,LocalPartyWorld? party=null)
    {
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1})
            {
                if(route.Key.Opcode is 120 or 143 or 36 or 42 or 72 or 39){yield return new(route.Key,new Scene(catalog,route.Value));continue;}
                if(route.Key.Opcode==44){yield return new(route.Key,new Supply(catalog,route.Value,party));continue;}
                if(route.Key.Opcode is 507 or 1565){yield return new(route.Key,route.Key.Opcode==507
                    ?new Supply(catalog,new Special(catalog,route.Value),party):new Special(catalog,route.Value));continue;}
            }
            yield return route;
        }
        BodyProbes.Register(1551,new ParseBodyProbe(body=>{if(body.Length!=4)throw new ProtocolException("Invalid face request");}));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1551),new Face(party));
        // 客户端按新格式发送时，正文前另有 13 字节公共头。
        foreach(var (op,length) in new (ushort,int)[]{(1858,4),(1859,1),(1860,1),(1861,3),(1862,8)})
        {
            var action=new Action(catalog,length,party);
            BodyProbes.Register(op,action);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),action);
        }
    }
    /// <summary>C1565 第 3 页：四个快捷格的表情，其余位置为零。</summary>
    public static bool FaceChoice(ReadOnlySpan<byte> body,out ImmutableArray<int> faces)
    {
        faces=[];
        if(body.Length!=44||BinaryPrimitives.ReadInt32LittleEndian(body)!=3||body[20..].IndexOfAnyExcept((byte)0)>=0)return false;
        faces=[BinaryPrimitives.ReadInt32LittleEndian(body[4..]),BinaryPrimitives.ReadInt32LittleEndian(body[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(body[12..]),BinaryPrimitives.ReadInt32LittleEndian(body[16..])];
        return true;
    }
    /// <summary>任何途径新得到的装备都登记进账号的装备图鉴；原件升级不产生新实例，因此不登记。</summary>
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Collect(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalDungeonCatalog catalog)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Collector(catalog,route.Value)):route;
    }

    private static LocalAccountSnapshot? Town(RouteContext context)
        =>context.ChannelId==LocalChannelCatalog.AeternaId
            &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{} c} account
            &&LocalAeternaEncounter.Open(c)&&context.Session.Snapshot.Get<LocalDungeonState>()?.Current(account)!=true?account:null;
    private static View Current(RouteContext context,LocalAccountSnapshot account)
    {
        if(Views.TryGetValue(context.Session,out var view)&&view.Matches(account))return view;
        view=new(account.Epoch,account.Selected!.Id);
        Views.AddOrUpdate(context.Session,view);
        return view;
    }
    private static ValueTask Send(RouteContext context,ushort sequence,byte kind,ushort op,byte[] data,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,sequence,data),token);
    private static async ValueTask ShowFacesAsync(RouteContext context,ushort sequence,View view,LocalAeternaProgress state,CancellationToken token)
    {
        await Send(context,sequence,0,1545,state.FaceList(),token);
        await Send(context,sequence,0,1546,state.FaceSelection(view.Character),token);
    }
    private static ValueTask Announce(RouteContext context,ushort sequence,string text,CancellationToken token)
        =>Send(context,sequence,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("永恒大陆 · "+text),token);

    private static async ValueTask<LocalAeternaProgress?> VisitAsync(RouteContext context,View view,CancellationToken token,
        bool sample=true,ImmutableArray<uint> gear=default)
    {
        int seconds=0;
        lock(view)
        {
            // 委托要求的是永恒大陆内的在线时长。
            if(sample&&context.ChannelId==LocalChannelCatalog.AeternaId)
            {
                seconds=(int)((Environment.TickCount64-view.Sampled)/1000);
                view.Sampled+=seconds*1000L;
            }
        }
        var outcome=(await context.Session.SubmitAsync(new LocalAeternaVisitCommand(seconds,gear),token)).Outcome as LocalAeternaOutcome;
        if(outcome is not {Ok:true,Progress:{} progress})
        {
            await context.RecordResultAsync("LocalAeternaProgressRejected",outcome?.Reason);
            return view.Progress;
        }
        lock(view)view.Progress=progress;
        return progress;
    }
    private static async ValueTask FieldAsync(RouteContext context,ushort sequence,View view,CancellationToken token)
    {
        if(view.Field is not {} field)return;
        await Send(context,sequence,0,2013,field.Snapshot(),token);
        if(field.HardNotice(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is not {} hard)return;
        view.HardUntil=BinaryPrimitives.ReadInt32LittleEndian(hard.AsSpan(12));
        await Send(context,sequence,0,2014,hard,token);
    }
    private static async ValueTask MissionAsync(RouteContext context,ushort sequence,LocalAeternaRules rules,LocalAeternaProgress progress,CancellationToken token)
    {
        if(progress.Level>=rules.MissionLevel)await Send(context,sequence,0,2016,progress.MissionBody(rules),token);
    }
    private static async ValueTask BooksAsync(RouteContext context,ushort sequence,LocalAeternaRules rules,LocalAeternaProgress progress,CancellationToken token)
    {
        await Send(context,sequence,0,2019,progress.MonsterBook(rules),token);
        await Send(context,sequence,0,2020,progress.GearBook(),token);
    }
    // N2015 先建立等级，其余窗口按等级初始化，顺序不能调换。
    private static async ValueTask PublishAsync(RouteContext context,ushort sequence,LocalDungeonCatalog catalog,LocalAccountSnapshot account,CancellationToken token)
    {
        var view=Current(context,account);
        var world=catalog.Expedition;byte area=(byte)account.Selected!.Area;
        lock(view)view.Field=view.Field is {} old&&old.Area==area?old.Refresh(DateTimeOffset.UtcNow.ToUnixTimeSeconds()):world.Field(area);
        var progress=await VisitAsync(context,view,token);
        if(progress is not null)await Send(context,sequence,0,2015,progress.Profile(),token);
        await FieldAsync(context,sequence,view,token);
        if(progress is null)return;
        await MissionAsync(context,sequence,world.Rules,progress,token);
        await Send(context,sequence,0,2017,progress.WorkshopBody(),token);
        await BooksAsync(context,sequence,world.Rules,progress,token);
    }
    private static byte LevelOf(RouteContext context)
        =>Views.TryGetValue(context.Session,out var view)&&view.Progress is {} progress?progress.Level:(byte)1;

    /// <summary>怪物补刷、困难首领倒计时换轮和在线时长到点时为真。</summary>
    public static bool Due(RouteContext context)
    {
        if(context.ChannelId!=LocalChannelCatalog.AeternaId||!Views.TryGetValue(context.Session,out var view)||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} account||!view.Matches(account))return false;
        if(Environment.TickCount64-view.Sampled>=SampleMilliseconds)return true;
        if(Town(context) is null||view.Field is not {} field)return false;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return field.Pending.Any(x=>x.Due<=now)||view.HardUntil>0&&view.HardUntil<=now;
    }
    public static async ValueTask PulseAsync(RouteContext context,LocalAeternaRules rules,CancellationToken token)
    {
        if(!Views.TryGetValue(context.Session,out var view))return;
        if(Town(context) is not null)
        {
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();bool changed;
            lock(view)
            {
                var next=view.Field?.Refresh(now);
                changed=next!=view.Field||view.HardUntil>0&&view.HardUntil<=now;
                view.Field=next;
            }
            if(changed)await FieldAsync(context,0,view,token);
        }
        if(Environment.TickCount64-view.Sampled<SampleMilliseconds)return;
        var before=view.Progress;
        if(await VisitAsync(context,view,token) is {} progress&&before is not null&&(progress.Online!=before.Online||progress.Day!=before.Day))
            await MissionAsync(context,0,rules,progress,token);
    }

    private sealed class Scene(LocalDungeonCatalog catalog,IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe p||p.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            if(context.ChannelId!=LocalChannelCatalog.AeternaId)
            {
                var other=await inner.HandleAsync(packet,context,token);
                await FacesAsync();
                return other;
            }
            if(packet.Opcode==36&&session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {Town:LocalAeternaEncounter.Town} from)
            {
                var move=LocalEntryPackets.ReadTownChangeRequest(packet.Body);
                if(move.Town==LocalAeternaEncounter.Town&&move.Area!=from.Area&&!catalog.Expedition.CanMove((byte)from.Area,move.Area,LevelOf(context)))
                {
                    await Send(context,packet.Sequence,1,36,LocalEntryPackets.TownChangeRejected(move.Town,move.Area),token);
                    return new("LocalAeternaAreaRejected");
                }
            }
            var prior=session.Snapshot.Get<LocalDungeonState>();
            var routed=await inner.HandleAsync(packet,context,token);
            if(packet.Opcode!=39)
            {
                if(Town(context) is {} account)await PublishAsync(context,packet.Sequence,catalog,account,token);
                await FacesAsync();
                return routed;
            }
            if(prior is not {DungeonCleared:false}||session.Snapshot.Get<LocalDungeonState>() is not {DungeonCleared:true,Definition.Aeterna:not null}
                ||session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:not null} owner)return routed;
            if(await VisitAsync(context,Current(context,owner),token) is not {} progress)return routed;
            await Send(context,packet.Sequence,0,2015,progress.Profile(),token);
            await MissionAsync(context,packet.Sequence,catalog.Expedition.Rules,progress,token);
            await Send(context,packet.Sequence,0,2019,progress.MonsterBook(catalog.Expedition.Rules),token);
            // 客户端不会自己提示探险经验，通关后由公告说明。
            int gained=session.Snapshot.Get<LocalDungeonState>()!.Definition!.Aeterna!.Experience;
            await Announce(context,packet.Sequence,progress.Level>=catalog.Expedition.Rules.MaximumLevel?"已通关，探险等级已满。"
                :$"已通关，获得 {gained} 点探险经验，当前探险等级 {progress.Level}。",token);
            return routed;

            // 皮肤仓库的表情页按连接保存，角色进入城镇时发一次。
            async ValueTask FacesAsync()
            {
                if(packet.Opcode is not (120 or 143)||session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:not null} actor)return;
                var view=Current(context,actor);
                if(view.FacesSent||(view.Progress??await VisitAsync(context,view,token)) is not {} state)return;
                view.FacesSent=true;
                if(!state.Faces.IsEmpty)await ShowFacesAsync(context,packet.Sequence,view,state,token);
            }
        }
    }

    private sealed class Action(LocalDungeonCatalog catalog,int length,LocalPartyWorld? party):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Body.Length==length||packet.Body.Length==length+13;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 客户端收到失败回包时不显示任何内容，原因只能另发公告。
            async ValueTask<RouteResult> Reject(string text,string? detail=null)
            {
                await Send(context,packet.Sequence,1,packet.Opcode,LocalEntryPackets.Failure(20),token);
                await Announce(context,packet.Sequence,text,token);
                return new("LocalAeternaRejected",detail??text);
            }
            if(context.ChannelId!=LocalChannelCatalog.AeternaId)return await Reject("请从永恒大陆频道进入。");
            if(!Accepts(packet)||Town(context) is not {} account||!Views.TryGetValue(context.Session,out var view)||!view.Matches(account))
                return await Reject("当前状态不能操作，请重新进入该区域后再试。");
            byte[] body=packet.Body[^length..];
            if(packet.Opcode==1858)return await EnterAsync(packet,context,account.Selected!,view,BinaryPrimitives.ReadInt32LittleEndian(body),Reject,token);

            var world=catalog.Expedition;var rules=world.Rules;
            SessionCommand command=packet.Opcode switch
            {
                1859=>new LocalAeternaClaimCommand(LocalAeternaClaimKind.Level,body[0]),
                1860=>new LocalAeternaClaimCommand(LocalAeternaClaimKind.Mission,body[0]),
                1861=>new LocalAeternaCraftCommand(body[0],body[1],body[2]),
                _=>new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)),BinaryPrimitives.ReadInt32LittleEndian(body))
            };
            // 加速按钮连点会重复发同一请求，剩余时间已被上一笔扣过。
            if(command is LocalAeternaCraftCommand {Action:2} speed&&view.Catalyst is var last&&last.Slot==speed.Slot&&last.Value==speed.Value
                &&Environment.TickCount64-last.Time<500)
            {
                await Send(context,packet.Sequence,0,2017,view.Progress!.WorkshopBody(),token);
                return await Reject("上一笔加速已经处理。");
            }
            if(packet.Opcode==1860)await VisitAsync(context,view,token);
            var outcome=(await context.Session.SubmitAsync(command,token)).Outcome as LocalAeternaOutcome
                ??throw new ProtocolException("Expedition owner omitted its result");
            if(outcome.Progress is {} progress)lock(view)view.Progress=progress;
            var state=view.Progress!;
            if(!outcome.Ok)
            {
                var rejected=await Reject(LocalUseItemRules.Notice(outcome.Reason),outcome.Reason);
                await StateAsync();
                return rejected;
            }
            var ack=packet.Opcode==1862?new byte[]{1}:new byte[packet.Opcode==1861?9:5];
            ack[0]=1;
            // 只有领取成品时才填结果行号，客户端用它显示得到的是哪一件。
            if(outcome.Product is {} product)BinaryPrimitives.WriteInt32LittleEndian(ack.AsSpan(5),product.Line);
            if(command is LocalAeternaCraftCommand {Action:2} paid)view.Catalyst=(paid.Slot,paid.Value,Environment.TickCount64);
            await Send(context,packet.Sequence,1,packet.Opcode,ack,token);
            await Send(context,packet.Sequence,0,13,LocalAssetsModule.BagPacket(outcome.Assets!),token);
            await StateAsync();
            if(outcome.Product is {} made)
            {
                await MissionAsync(context,packet.Sequence,rules,state,token);
                if(rules.Entry(made.Item)!=0)await Send(context,packet.Sequence,0,2020,state.GearBook(),token);
                if(made.Great)await Announce(context,packet.Sequence,"制作大成功",token);
            }
            return new("LocalAeterna"+packet.Opcode,command.ToString());

            async ValueTask StateAsync()
            {
                switch(packet.Opcode)
                {
                    case 1859:await Send(context,packet.Sequence,0,2015,state.Profile(),token);break;
                    case 1860:await MissionAsync(context,packet.Sequence,rules,state,token);break;
                    case 1861:await Send(context,packet.Sequence,0,2017,state.WorkshopBody(),token);break;
                    default:await BooksAsync(context,packet.Sequence,rules,state,token);break;
                }
            }
        }

        private async ValueTask<RouteResult> EnterAsync(WirePacket packet,RouteContext context,LocalCharacter c,View view,int id,
            Func<string,string?,ValueTask<RouteResult>> reject,CancellationToken token)
        {
            if(view.Field is not {} field)return await reject("当前状态不能入场，请重新进入该区域后再试。","Scene");
            async ValueTask<RouteResult> Reject(string text,string reason)
            {
                var rejected=await reject(text,reason);
                await FieldAsync(context,packet.Sequence,view,token);
                return rejected;
            }
            if(field.Pick(id,c,LevelOf(context),out var denial) is not {} point)return await Reject(denial,$"Point {id}: {denial}");
            var arena=catalog.Expedition.Arena(field.Area,point);
            var result=await context.Session.SubmitAsync(new LocalDungeonEnterCommand(arena.Id,true,0)
                {AeternaEntry=arena,Difficulty=arena.Difficulty},token);
            if(result.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} start)
            {
                var failed=result.Outcome as LocalDungeonOutcome;
                return await Reject(failed?.Rejection switch
                {
                    LocalDungeonRejection.MaterialUnavailable=>$"需要 {point.Target!.Cost} 枚未锁定的守护神的金币，本次未扣门票和疲劳。",
                    LocalDungeonRejection.FatigueUnavailable=>"至少需要 1 点疲劳值，本次未扣门票和疲劳。",
                    _=>"入场记录保存失败，请稍后再试，本次未扣门票和疲劳。"
                },failed?.Reason??result.Status);
            }
            lock(view)view.Field=view.Field!.Consume(id,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if(party is not null)await party.SetInDungeonAsync(context.Session,true,token);
            await Send(context,packet.Sequence,1,1858,[1,0,0,0,0,255,255,255,255],token);
            await FieldAsync(context,packet.Sequence,view,token);
            // C1858 从城镇直接入场，没有 C15 的场景准备；缺 N27 时客户端停在城镇场景无法加载地图。
            await Send(context,packet.Sequence,0,27,LocalDungeonPackets.SelectorPreparation47(),token);
            await LocalDungeonFlow.SendEntryAsync(start,context,packet.Sequence,false,token);
            return new("LocalAeternaEntered",$"{arena.Id}/{id}/{point.Target!.Group}");
        }
    }

    // 客户端按道具的动作类型走 C44 或 C507，C507 只带格子号，道具以背包为准。
    // 经验胶囊和移动卷轴：效果由服务端结算，其余永恒大陆道具走普通消耗品流程。
    private sealed class Supply(LocalDungeonCatalog catalog,IFrameHandler inner,LocalPartyWorld? party):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe p||p.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalQuestTicketDto? action=null;LocalPotionUseRequest use;
            if(packet.Opcode==LocalQuestTicketPackets.UseOpcode)
            {
                if(packet.Body.Length!=19||(action=LocalQuestTicketPackets.Read(packet.Body)).List!=0
                    ||context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==action.Slot) is not {} item)
                    return await inner.HandleAsync(packet,context,token);
                use=new(action.Slot,action.List,0,item.Template.TemplateId,0);
            }
            else use=LocalPotionPackets.Read(packet.Body);
            var world=catalog.Expedition;
            var (capsule,way)=world.Supply(use.TemplateId);
            if(use.List!=0||capsule==0&&way.IsEmpty)return await inner.HandleAsync(packet,context,token);
            async ValueTask<RouteResult> Reject(string text)
            {
                await Send(context,packet.Sequence,1,packet.Opcode,action is null?LocalPotionPackets.Rejected(use):LocalQuestTicketPackets.Rejected(action),token);
                await Announce(context,packet.Sequence,text,token);
                return new("LocalAeternaSupplyRejected",text);
            }
            if(Town(context) is not {} account)return await Reject("请在永恒大陆城镇使用，未扣道具。");
            var view=Current(context,account);
            if(!way.IsEmpty)
            {
                int required=world.AreaLevel((byte)way[0]);
                if(LevelOf(context)<required)return await Reject($"前往该区域需要探险等级 {required} 级，未扣道具。");
                var c=account.Selected!;
                if((c.Area,c.X,c.Y)==((ushort)way[0],(ushort)way[1],(ushort)way[2]))return await Reject("已经在卷轴的目的地，未扣道具。");
            }
            var spent=(await context.Session.SubmitAsync(new LocalAeternaCapsuleCommand(use.Slot,use.TemplateId,capsule),token)).Outcome as LocalAeternaOutcome
                ??throw new ProtocolException("Expedition owner omitted its result");
            if(!spent.Ok)return await Reject(LocalUseItemRules.Notice(spent.Reason));
            lock(view)view.Progress=spent.Progress;
            await Send(context,packet.Sequence,1,packet.Opcode,action is null?LocalPotionPackets.Accepted(use):LocalQuestTicketPackets.Accepted(action),token);
            var left=spent.Assets!.Items.SingleOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
            await Send(context,packet.Sequence,0,14,left is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[use.Slot])
                :LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(left)]),token);
            if(way.IsEmpty)
            {
                await PublishAsync(context,packet.Sequence,catalog,spent.Account,token);
                return new("LocalAeternaCapsule",$"{use.TemplateId} level={spent.Progress!.Level}");
            }
            var snapshot=context.Session.Snapshot;
            var target=new LocalGmSelection(context.Session.Id,spent.Account.Account,view.Character,view.Epoch,snapshot.Get<LocalChannelState>()?.SelectionGeneration);
            var moved=await context.Session.SubmitAsync(new LocalSemiRaidLobbyCommand(target,
                new(LocalAeternaEncounter.Town,(ushort)way[0],(ushort)way[1],(ushort)way[2],5)),token);
            if(moved.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged,State.Selected:{} arrived})
                return new("LocalAeternaScrollFailed",moved.Status);
            var actor=LocalEntryModule.View(arrived);
            await Send(context,packet.Sequence,0,23,LocalEntryPackets.Area(actor),token);
            await Send(context,packet.Sequence,0,24,LocalEntryPackets.Town(actor),token);
            if(party is not null)await party.UpdateTownAsync(context.Session,actor,token);
            if(Town(context) is {} here)await PublishAsync(context,packet.Sequence,catalog,here,token);
            return new("LocalAeternaScroll",$"{use.TemplateId} area={way[0]}");
        }
    }

    // C507 的表情和精髓、C1565 的表情页；其余请求原样交给各自的功能。
    private sealed class Special(LocalDungeonCatalog catalog,IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe p||p.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:not null} account)
                return await inner.HandleAsync(packet,context,token);
            SessionCommand? command=null;LocalQuestTicketDto? use=null;
            if(packet.Opcode==1565)
            {
                if(FaceChoice(packet.Body,out var faces))command=new LocalAeternaFaceChoiceCommand(faces);
            }
            else if(packet.Body.Length==19&&LocalQuestTicketPackets.Read(packet.Body) is {List:0} request
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot) is {} item)
            {
                use=request;
                var (face,upgrades)=catalog.Expedition.Action(item.Template.TemplateId);
                if(use.Action==203&&face!=0)command=new LocalAeternaFaceCommand(use.Slot,item.Template.TemplateId,face);
                if(use.Action==136&&!upgrades.IsEmpty)command=new LocalAeternaEssenceCommand(use.Slot,item.Template.TemplateId,(int)use.Argument1,upgrades);
            }
            if(command is null)return await inner.HandleAsync(packet,context,token);
            var view=Current(context,account);
            string? refused=context.Session.Snapshot.Get<LocalDungeonState>()?.Current(account)==true?"请回到城镇后再使用。":null;
            var outcome=refused is null?(await context.Session.SubmitAsync(command,token)).Outcome as LocalAeternaOutcome
                ??throw new ProtocolException("Expedition owner omitted its result"):null;
            bool ok=outcome is {Ok:true};
            if(ok)lock(view)view.Progress=outcome!.Progress;
            byte[] ack=use is not null?ok?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use)
                :ok?[1,..packet.Body]:LocalEntryPackets.Failure(20);
            await Send(context,packet.Sequence,1,packet.Opcode,ack,token);
            if(!ok)
            {
                refused??=LocalUseItemRules.Notice(outcome!.Reason);
                await Send(context,packet.Sequence,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("永恒大陆 · "+refused),token);
                return new("LocalAeternaSpecialRejected",outcome?.Reason??refused);
            }
            if(outcome!.Assets is {} assets)await Send(context,packet.Sequence,0,13,LocalAssetsModule.BagPacket(assets),token);
            if(command is LocalAeternaFaceCommand or LocalAeternaFaceChoiceCommand)
                await ShowFacesAsync(context,packet.Sequence,view,outcome.Progress!,token);
            return new("LocalAeternaSpecial",command.GetType().Name);
        }
    }
    private sealed class Face(LocalPartyWorld? party):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            int face=packet.Body.Length==4?BinaryPrimitives.ReadInt32LittleEndian(packet.Body):0;
            if(face==0||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} c} account||!Views.TryGetValue(context.Session,out var view)
                ||!view.Matches(account)||view.Progress?.FacesOf(c.Id).Contains(face)!=true)return new("LocalFaceRejected");
            var body=new byte[6];
            BinaryPrimitives.WriteUInt16LittleEndian(body,c.Id);packet.Body.CopyTo(body,2);
            await Send(context,packet.Sequence,0,1523,body,token);
            if(party is not null)await party.FaceAsync(context.Session,body,token);
            return new("LocalFace",face.ToString());
        }
    }

    private sealed class Collector(LocalDungeonCatalog catalog,IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe p||p.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result=await inner.HandleAsync(packet,context,token);
            var after=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if(before is null||after is null||before.Items==after.Items&&before.Weapons==after.Weapons
                ||before.CharacterId!=after.CharacterId||before.Epoch!=after.Epoch
                ||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected.Level:>=100} account)return result;
            var rules=catalog.Expedition.Rules;
            var held=LocalItemRules.All(before).Select(x=>x.InstanceId).ToHashSet();
            var gear=LocalItemRules.All(after).Where(x=>x.Template.Kind is LocalItemKind.Equipment or LocalItemKind.Weapon&&!held.Contains(x.InstanceId))
                .Select(x=>rules.Entry(x.Template.TemplateId)).Where(id=>id!=0).ToImmutableArray();
            if(gear.IsEmpty)return result;
            var view=Views.TryGetValue(context.Session,out var found)&&found.Matches(account)?found:null;
            if(view?.Progress is {} known&&gear.All(known.Gear.Contains))return result;
            var progress=await VisitAsync(context,view??new(account.Epoch,account.Selected.Id),token,false,gear);
            if(view is not null&&progress is not null)await Send(context,packet.Sequence,0,2020,progress.GearBook(),token);
            return result;
        }
    }
}
