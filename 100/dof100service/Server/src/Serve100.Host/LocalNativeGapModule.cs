using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 其他模块都没接的原生请求。规则：
/// 1. 能按本地存档完成的（角色收藏簿登记/解除）走真逻辑；
/// 2. C1723 校验已完成的冒险团展示类别，保留无效请求的原生失败码；
/// 3. 黑鸦之境已移到 LocalBlackCrowModule；
/// 4. 本服还没有对应玩法状态的，回失败包让客户端界面解锁，不伪造成功；
/// 5. 心跳和客户端上报，原生服务端不回包，这里只记录结果。
/// 只在没有其他路由接管同一个 opcode 时生效。
/// </summary>
public static class LocalNativeGapModule
{
    public const ushort TitleQuestOpcode=LocalTitleQuestPackets.Report,RaidMovieOpcode=651,BookRegisterOpcode=1469,BookRemoveOpcode=1470,
        FameRefreshOpcode=1723,SquadSaveOpcode=1718,SquadNoticeOpcode=1762;
    // 无直接回包的上报：两种心跳、客户端运行日志，以及成品服抓包里同样不回包的 465/468/498/687/1256/1314/1426/1532/1563/1927。
    private static readonly ushort[] Silent=[1928,1270,585,465,468,498,687,1256,1314,1426,1532,1563,1927];
    // 本服暂无玩法状态的请求及失败码：碧血玉/玉荣合成封装 4（与罗盘操作失败同码），回归签到 7。
    private static readonly (ushort Op,ushort Code)[] Unavailable=
    [
        (1783,4),(1784,4),(1822,4),(1823,4)
    ];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        SqliteStateStore? store,LocalTitleQuestModule? titles=null)
    {
        var taken=new HashSet<RouteKey>();
        foreach(var route in routes)
        {
            taken.Add(route.Key);
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:46 or 64 or 1829 or 1715}
                ?new(route.Key,new LocalMileageLedger.Refresh(route.Value)):route;
        }
        var extra=new List<(ushort Op,IFrameHandler Handler)>
        {
            (RaidMovieOpcode,new RaidMovie()),
            (FameRefreshOpcode,new FameRefresh()),
            (SquadSaveOpcode,new SquadSave(store)),
            (1759,new AttendanceClaim()),
            (1911,new MileageStatus(store)),
            (BookRegisterOpcode,new Book(store)),
            (BookRemoveOpcode,new Book(store))
        };
        if(titles!=null)
        {
            extra.Add((TitleQuestOpcode,titles));
            extra.Add((LocalTitleQuestPackets.Clone,titles));
            BodyProbes.Register(LocalTitleQuestPackets.Clone,new ParseBodyProbe(body=>LocalTitleQuestPackets.ReadClone(body)));
        }
        // 本版 0334FC2E 是六个 U32，05027944 是三个 U8 与四组 U8/U32/U32。
        // 034D4C0E 写 C960 U8、5 个 U32 和 U16。上报没有直接应答，不保存环境值。
        foreach(ushort opcode in new ushort[]{123,171,217,960})
        {
            if(taken.Contains(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode)))continue;
            var report=new Statistics(opcode);
            BodyProbes.Register(opcode,report);
            extra.Add((opcode,report));
        }
        extra.AddRange(Silent.Select(op=>(op,(IFrameHandler)new Quiet())));
        extra.AddRange(Unavailable.Select(row=>(row.Op,(IFrameHandler)new Refuse(row.Code))));
        // 任务号和次数都是 u32，次数的高位零会被当成补齐裁掉。
        BodyProbes.Register(TitleQuestOpcode,new ParseBodyProbe(body=>LocalTitleQuestPackets.Read(body)));
        // 531 字节，末尾是最后一格的技能，常为 0。
        BodyProbes.Register(SquadSaveOpcode,new ParseBodyProbe(body=>LocalRaidSquadPackets.Read(body)));
        BodyProbes.Register(BookRegisterOpcode,new ParseBodyProbe(body=>LocalAdventurePackets.ReadBook(body,true)));
        BodyProbes.Register(BookRemoveOpcode,new ParseBodyProbe(body=>LocalAdventurePackets.ReadBook(body,false)));
        BodyProbes.Register(1759,new ParseBodyProbe(body=>{if(body.Length!=32)throw new ProtocolException("C1759 length");}));
        BodyProbes.Register(1911,new ParseBodyProbe(body=>{if(body.Length!=21)throw new ProtocolException("C1911 length");}));
        foreach(var (op,handler) in extra)
        {
            RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,op);
            if(taken.Add(key))yield return new(key,handler);
        }
    }

    private static ValueTask Send(RouteContext context,WirePacket packet,byte type,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,type,opcode,packet.Sequence,body),token);

    public static byte[] Failure(ushort code)
    {
        var body=new byte[3];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),code);
        return body;
    }

    internal sealed class Statistics(ushort opcode):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Opcode==opcode&&(opcode switch
        {
            123=>packet.Body.Length==24,
            171=>packet.Body.Length==39&&packet.Body[2]==4,
            217=>packet.Body.Length==3&&packet.Body[0]<=1,
            960=>packet.Body.Length==23,
            _=>false
        });
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(!Accepts(packet))return ValueTask.FromResult(new RouteResult("NativeStatisticsInvalid",$"op={opcode}"));
            // C217 是客户端读包越界报告，只记录发生问题的包类别和编号。
            string detail=opcode==217?$"op=217;category={packet.Body[0]};reported={BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(1))}":$"op={opcode}";
            return ValueTask.FromResult(new RouteResult("NativeNoReply",detail));
        }
    }

    private sealed class Quiet:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("NativeNoReply",$"op={packet.Opcode}"));
    }

    private sealed class Refuse(ushort code):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await Send(context,packet,1,packet.Opcode,Failure(code),token);
            return new("NativeUnavailable",$"op={packet.Opcode};code={code}");
        }
    }

    // C1723 为设置展示类别。不发奖。实抓 u32 3005（未完成）仍回 00 01。
    private sealed class FameRefresh:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length is 2 or 4&&packet.Body.AsSpan(2).IndexOfAnyExcept((byte)0)<0
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:not null})
            {
                ushort category=BinaryPrimitives.ReadUInt16LittleEndian(packet.Body);
                var result=await context.Session.SubmitAsync(new LocalAdventureCommand(FameRefreshOpcode,category),token);
                if(result.Outcome is LocalAdventureOutcome {Accepted:true})
                {
                    await Send(context,packet,1,FameRefreshOpcode,[1,packet.Body[0],packet.Body[1]],token);
                    return new("NativeChallengeFeatured",category.ToString());
                }
            }
            await Send(context,packet,1,FameRefreshOpcode,[0,1],token);
            return new("NativeFameRefresh",Convert.ToHexString(packet.Body));
        }
    }

    // C1911 正文末尾为动作和参数：0=领任务点数（任务编号），1=领累计点数里程碑（0..3），2=领成就，3=打开页面。
    // 应答为结果码（0 成功）、动作、参数；客户端收到应答才会允许再次点击，所以拒绝也用结果码。
    private sealed class MileageStatus(SqliteStateStore? store):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(store!=null&&packet.Body.Length==21
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:not null} account
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} wallet&&wallet.Current(account))
            {
                int action=BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(13)),argument=BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(17));
                bool opened=action==3,claimed=false;
                long balance=wallet.Mileage;
                if(action==0)claimed=await store.ClaimMileageMissionAsync(account,argument,token);
                else if(action==1&&(await store.ReadMileageStateAsync(account,token)).CanClaimStage(argument))
                {
                    var effect=await context.Session.SubmitAsync(new LocalMileageStageCommand(packet.Sequence,argument,Guid.NewGuid().ToString("N")),token);
                    if(effect.Outcome is LocalMileageOutcome {Result:LocalMileageStatus.StageClaimed} paid){claimed=true;balance=paid.After;}
                }
                else if(action==2&&(await store.ReadMileageStateAsync(account,token)).Achievements.SingleOrDefault(r=>r.Id==argument) is {} row)
                {
                    // 001FD250 只发送成就编号。重发不能消耗已达标的下一档。
                    string intent=$"achievement:{context.Session.Id:N}:{account.Epoch}:{account.Selected.Id}:{packet.Sequence}:{argument}";
                    var key=new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(intent)).AsSpan(0,16));
                    var effect=await context.Session.SubmitAsync(new LocalMileageStageCommand(packet.Sequence,row.Claimed,key.ToString("N"),argument),token);
                    if(effect.Outcome is LocalMileageOutcome {Result:LocalMileageStatus.StageClaimed} paid){claimed=true;balance=paid.After;}
                }
                var m=await store.ReadMileageMissionAsync(account,token);
                var state=await store.ReadMileageStateAsync(account,token);
                LocalMileageLedger.Remember(context.Session,account,state);
                var template=Serve100.Protocol.Native.NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==2091);
                await Send(context,packet,1,1911,opened?[1]:new PacketWriter(13).U8(1).U32(claimed?0u:1u).U32((uint)action).U32((uint)argument).Bytes(),token);
                if(balance!=wallet.Mileage)
                    await Send(context,packet,0,524,LocalMileagePackets.Change(wallet.Mileage,balance,m?.ByCashshop??balance,
                        m?.DailyOn(LocalMileageLedger.Day(DateTimeOffset.UtcNow))??0),token);
                await Send(context,packet,0,413,LocalMileagePackets.Login(balance,m?.ByCashshop??balance,
                    m?.DailyOn(LocalMileageLedger.Day(DateTimeOffset.UtcNow))??0),token);
                await Send(context,packet,0,2091,LocalMileageLedger.Objectives(template.Body,state),token);
                return new(opened?"LocalMileageStatus":claimed?"LocalMileageClaimed":"LocalMileageClaimRejected",$"action={action};argument={argument}");
            }
            await Send(context,packet,1,1911,Failure(7),token);
            return new("LocalMileageStatusRejected");
        }
    }
    // C1759 回归活动欢迎礼、签到、推荐图领取。
    private sealed class AttendanceClaim:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>LocalSupportGiftModule.ClaimAttendance(packet,context,token);
    }

    // C1718 保存小队模式精锐角色（成品服 20261222-012611 #667/#668）：编成写进账号文档 raid_squad、角色文档
    // raid_squad_write，只推 N1762（账号全部已保存的种类），不回 S1718。重登和进团本频道时再推一次。
    // 黑鸦小队已在使用这份编成；拒绝时还原 N1762。其它频道保留 cls=1 的 1762 类型 1/码 14。
    private sealed class SquadSave(SqliteStateStore? store):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte[]? state=null;
            string reason="Scene";
            var snapshot=context.Session.Snapshot;
            bool crow=context.ChannelId==LocalBlackCrowModule.ChannelId;
            bool deployed=crow&&snapshot.Get<LocalBlackCrowState>() is {Mode:LocalBlackCrowRules.SquadMode,Active:true} challenge
                &&snapshot.Get<LocalAccountSnapshot>() is {} owner&&challenge.Current(owner,snapshot.Get<LocalChannelState>());
            if(context.ChannelId==LocalChannelCatalog.DarkDimensionId&&snapshot.Get<LocalDungeonState>() is
                {Gate:LocalDarkDimension.Gate,Definition.Id:LocalDarkDimension.Trace,Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready})
                deployed=true;
            if(!deployed&&store is not null&&snapshot.Get<LocalAccountSnapshot>() is {Selected:not null,Phase:LocalEntryPhase.TownReady} account)
                try
                {
                    var (kind,rows)=LocalRaidSquadPackets.Read(packet.Body);
                    var saved=await store.WriteRaidSquadAsync(account,new(kind,[..rows.Select(row=>row is null?null
                        :new LocalRaidSquadMember(row.CharacterId,[..row.Skills],row.IsEventApc,row.EventApcId))]),packet.Sequence,token);
                    if(saved is {} squads)
                    {
                        if(kind==LocalBlackCrowEliteTeam.DarkGroup)LocalBlackCrowEliteModule.ClearTrace(context.Session);
                        state=SquadState(squads);
                    }
                    else reason="Character";
                }
                catch(Exception ex) when(ex is ProtocolException or LocalEntryPersistenceException or LocalEntryLeaseException or InvalidDataException)
                {reason=ex.GetType().Name;}
            if(state is null)
            {
                if(crow&&store is not null&&await SavedSquads(store,context,token) is {} saved)
                {
                    await Send(context,packet,0,SquadNoticeOpcode,saved,token);
                    return new("NativeSquadSaveRejected",$"length={packet.Body.Length};{reason}");
                }
                var failure=new byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(failure,1);
                BinaryPrimitives.WriteInt32LittleEndian(failure.AsSpan(4),14);
                await Send(context,packet,1,SquadNoticeOpcode,failure,token);
                return new("NativeSquadSaveRejected",$"length={packet.Body.Length};{reason}");
            }
            await Send(context,packet,0,SquadNoticeOpcode,state,token);
            return new("NativeSquadSaved",$"length={packet.Body.Length}");
        }
    }

    internal static byte[] SquadState(IEnumerable<LocalRaidSquad> squads)=>LocalRaidSquadPackets.State(squads.OrderBy(s=>s.Kind)
        .Select(s=>(s.Kind,s.Members.Select(m=>m is null?null:new LocalRaidSquadRow(m.IsEventApc,m.EventApcId,
            m.IsEventApc?0:checked((int)m.CharacterId),[..m.Skills])).ToArray())).ToArray());

    /// <summary>已保存的小队编成 N1762；没有保存过时返回 null。读不出来只影响这份界面数据，不拦进城。</summary>
    internal static async ValueTask<byte[]?> SavedSquads(object store,RouteContext context,CancellationToken token)
    {
        if(store is not ILocalRaidSquadStore source||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:not null} account)return null;
        try
        {
            var squads=await source.ReadRaidSquadsAsync(account,token);
            return squads.IsEmpty?null:SquadState(squads);
        }
        catch(Exception ex) when(ex is LocalEntryPersistenceException or LocalEntryLeaseException or InvalidDataException or ProtocolException){return null;}
    }

    // C651 首字节是攻坚结算动画阶段。跳过动画只影响客户端演出：回 01；阶段 0 另推空的 N586。
    private sealed class RaidMovie:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length<1||packet.Body[0]>1)return new("NativeRaidMovieMalformed");
            await Send(context,packet,1,RaidMovieOpcode,[1],token);
            if(packet.Body[0]==0)await Send(context,packet,0,586,[],token);
            return new("NativeRaidMovieSkipped",$"stage={packet.Body[0]}");
        }
    }

    // 角色收藏簿。C1469：u8 频道组 + u32 角色号 + u8 职业 + u8 成长字节；C1470：u8 职业 + u8 成长字节。
    // 成长字节低 4 位是转职，高 4 位是觉醒；登记按 (职业,转职) 记一名角色。
    // 登记成功回 01 + u32 3 + 三字节分组标记 {职业组,1,0} + u32 52 + 该角色的 52 字节名册行；分组标记只有职业 0 的样本。解除回 01；两者之后都刷新 N1331。
    private sealed class Book(SqliteStateStore? store):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool register=packet.Opcode==BookRegisterOpcode;
            byte job,grow,awakening;
            uint? character;
            try{(job,grow,awakening,character)=LocalAdventurePackets.ReadBook(packet.Body,register);}
            catch(ProtocolException){return await Reject("Malformed");}
            byte branch=LocalAdventureBook.Branch(job,grow);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(store is null||account is not {Selected:not null,Phase:LocalEntryPhase.TownReady}
                ||context.Session.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel
                ||context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                ||context.Session.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return await Reject("Scene");
            bool saved;
            try{saved=await store.WriteAdventureBookSelectionAsync(account,job,branch,awakening,character,LocalAdventurePackets.CanList,token);}
            catch(Exception ex) when(ex is LocalEntryPersistenceException or LocalEntryLeaseException or InvalidDataException)
            {return await Reject(ex.GetType().Name);}
            if(!saved)return await Reject("Character");
            var (profile,_)=await LocalAdventureModule.Bootstrap(context,token);
            if(register)
            {
                var row=profile.Length>0?LocalAdventurePackets.MemberRow(profile,job,branch):null;
                if(row is null)return await Reject("Roster");
                await Send(context,packet,1,BookRegisterOpcode,[1,3,0,0,0,job,1,0,52,0,0,0,..row],token);
            }
            else await Send(context,packet,1,BookRemoveOpcode,[1],token);
            if(profile.Length>0)await Send(context,packet,0,LocalAdventurePackets.ProfileOpcode,profile,token);
            return new("LocalAdventureBook",$"op={packet.Opcode};job={job};branch={branch};character={character}");

            async ValueTask<RouteResult> Reject(string reason)
            {
                await Send(context,packet,1,packet.Opcode,Failure(7),token);
                return new("LocalAdventureBookRejected",reason);
            }
        }
    }
}
