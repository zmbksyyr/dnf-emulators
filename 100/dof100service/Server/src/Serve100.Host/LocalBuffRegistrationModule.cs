using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

public static class LocalBuffRegistrationModule
{
    private sealed record Stamp(Guid Owner,long Epoch,ushort Character,long Revision);
    private sealed class Projection
    {
        public Stamp? Last {get;set;}
        public long RefreshAt {get;set;}=long.MaxValue;
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        Func<DateTimeOffset>? clock=null)
    {
        // Slot is U16. Its high byte (and sometimes both bytes) is zero in a
        // normal bag request and must survive native frame length selection.
        BodyProbes.Register(1421,new ParseBodyProbe(body=>LocalBuffRegistrationPackets.Read(body)));
        var sent=new ConditionalWeakTable<GameSession,Projection>();var time=clock??(()=>DateTimeOffset.UtcNow);
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,new ProjectionHandler(route.Value,sent,time)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1421),new RegistrationHandler(sent,time));
    }
    private static byte[] Equipment(Projection projection,LocalAccountSnapshot account,LocalAssetsSnapshot assets,long now)
    {
        var slots=LocalBuffRegistrationRules.Slots(account,assets,now,out long refresh);
        projection.RefreshAt=refresh;
        return LocalBuffRegistrationPackets.Equipment(slots.Select(s=>new LocalBuffRegistrationWireSlot(s.Part,s.List,s.Slot)).ToArray());
    }
    private static async ValueTask Restore(RouteContext context,ushort sequence,Projection projection,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,long now,CancellationToken token)
    {
        // Reset only the selection first: N1361 is a toggle, not an absolute setter.
        var equipment=Equipment(projection,account,assets,now);
        var character=account.Selected!;
        await Send(context,1361,sequence,LocalBuffRegistrationPackets.Selection(0,equipment),token);
        ushort skill=character.Gameplay.BuffRegistration?.Skill??0;
        if(skill!=0&&character.Gameplay.Skills.Any(s=>s.Id==skill&&s.Level>0))
            await Send(context,1361,sequence,LocalBuffRegistrationPackets.Selection(skill,equipment),token);
    }
    private static ValueTask Send(RouteContext context,ushort opcode,ushort sequence,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    private sealed class RegistrationHandler(ConditionalWeakTable<GameSession,Projection> sent,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length!=6)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1421,packet.Sequence,
                    LocalBuffRegistrationPackets.Rejected()),token);
                return new("LocalBuffRegistrationRejected","Invalid registration length");
            }
            var dto=LocalBuffRegistrationPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalBuffRegistrationCommand(dto.Skill,dto.Part,dto.List,dto.Slot),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Buff registration omitted its owner outcome");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Buff registration owner is retired");
            bool accepted=outcome.Result is LocalGameplayStatus.Accepted or LocalGameplayStatus.Unchanged;
            await context.RecordResultAsync("LocalBuffRegistration"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.Skill,dto.Part,dto.List,dto.Slot,outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1421,packet.Sequence,
                accepted?LocalBuffRegistrationPackets.Accepted():LocalBuffRegistrationPackets.Rejected()),token);
            if(outcome.Account.Selected is {} character&&outcome.Assets is {} assets&&assets.Current(outcome.Account))
            {
                var projection=sent.GetOrCreateValue(context.Session);
                await Restore(context,packet.Sequence,projection,outcome.Account,assets,clock().ToUnixTimeSeconds(),token);
                projection.Last=new(outcome.Account.OwnerGuid,outcome.Account.Epoch,character.Id,assets.Revision);
            }
            if(!accepted)await Send(context,488,packet.Sequence,LocalServerNoticePackets.Announcement("BUFF强化登记未保存，请确认装备仍在当前角色背包或穿戴栏内后重试。"),token);
            return new("LocalBuffRegistration"+outcome.Result,outcome.Reason);
        }
    }
    // 只观察实际发给本人的 N2/1。组队时同一路由也会生成或转发队友的详情。
    private sealed class DetailObserver(ushort actor,Func<byte[],CancellationToken,ValueTask> send)
    {
        public bool Rebuilt {get;private set;}
        public ValueTask SendAsync(byte[] frame,CancellationToken token)
        {
            const int header=16,actorOffset=header+26;
            if(frame.Length>=actorOffset+2&&frame[0]==0&&frame[1]==2&&frame[2]==0&&frame[15]==0
                &&frame[header]==1&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(actorOffset))==actor)
                Rebuilt=true;
            return send(frame,token);
        }
    }
    private sealed class ProjectionHandler(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot;
            var observer=NativeGameCodec.Enabled&&before.Get<LocalAccountSnapshot>()?.Selected is {Gameplay.BuffRegistration.Items.Count:>0} actor
                ?new DetailObserver(actor.Id,context.SendAsync):null;
            var result=await inner.HandleAsync(packet,observer is null?context:context with {SendAsync=observer.SendAsync},token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id))
            {sent.Remove(context.Session);return result;}
            if(account.Phase!=LocalEntryPhase.TownReady)return result;
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            bool native=NativeGameCodec.Enabled&&!LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>());
            bool rebuilt=native&&observer?.Rebuilt==true;
            // 首次进图和每次过门都在加载完成后恢复。C37 重发只回 ACK。
            bool loaded=native&&packet.Opcode==37&&result.Outcome=="LocalDungeonLoaded"&&run?.Phase==LocalDungeonPhase.Ready;
            if(run is {Phase:not LocalDungeonPhase.Idle}&&(!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready
                ||character.Gameplay.BuffRegistration is null||!loaded&&!rebuilt))return result;
            var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets?.Current(account)!=true||!character.Gameplay.Initialized)return result;
            var projection=sent.GetOrCreateValue(context.Session);var last=projection.Last;
            var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,assets.Revision);
            long now=clock().ToUnixTimeSeconds();
            if(loaded||last is null||last.Owner!=stamp.Owner||last.Epoch!=stamp.Epoch||last.Character!=stamp.Character)
                await Restore(context,packet.Sequence,projection,account,assets,now,token);
            else if(character.Gameplay.BuffRegistration is {Items.Count:>0}
                &&(rebuilt||last.Revision!=stamp.Revision||packet.Opcode is 19 or 20||now>=projection.RefreshAt))
                await Send(context,1360,packet.Sequence,Equipment(projection,account,assets,now),token);
            projection.Last=stamp;
            return result;
        }
    }
}
