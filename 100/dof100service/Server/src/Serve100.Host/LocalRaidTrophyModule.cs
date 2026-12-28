using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

public static class LocalRaidTrophyModule
{
    private const ushort Buy=1737,ListNotice=1787;
    private sealed record Published(LocalRaidTrophyView View,uint Songs);
    private static readonly ConditionalWeakTable<GameSession,Published> Screens=new();
    // 04ABB541 写 U16 下标，04ABB550 写 U32 商品号。下标来自单字节格子。
    internal static (ushort Index,uint Sku) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6)throw new ProtocolException("Invalid raid trophy request length");
        return (BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[2..]));
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        BodyProbes.Register(Buy,new ParseBodyProbe(body=>Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Buy),new Handler());
    }

    internal static uint Songs(LocalAssetsSnapshot assets)=>
        checked((uint)assets.Items.Where(row=>row.Location==LocalItemRules.CommonInventoryLocation
            &&row.Template.TemplateId==LocalNormalFiend.Song).Sum(r=>(long)r.Count));

    internal static bool Changed(GameSession session,DateTimeOffset now)
    {
        var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:not null} account
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account))return false;
        bool known=Screens.TryGetValue(session,out var prior);
        return known&&prior!.View.Week!=LocalOculusEntryRules.Periods(now).Week&&prior.View.Rows.Length>0
            ||(prior?.Songs??0)!=Songs(assets);
    }

    internal static byte[] ListBody(LocalRaidTrophyView view)
    {
        var writer=new PacketWriter().U16((ushort)view.Rows.Length);
        foreach(var row in view.Rows)writer.U32(row.Sku);
        return writer.Bytes();
    }

    internal static async ValueTask<int> RefreshAsync(RouteContext context,ushort seq,CancellationToken token,bool purchase=false)
    {
        var session=context.Session;
        var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} account||
            snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account))return 0;
        long selection=snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
        var view=LocalRaidTrophy.View(assets,selection,DateTimeOffset.UtcNow);
        uint held=Songs(assets);
        Screens.TryGetValue(session,out var prior);
        int count=0;
        if(purchase||held>0||prior?.Songs>0)
        {
            int rubies=0;
            try
            {
                var effect=await session.SubmitAsync(new LocalAdventureCommand(1395,actor.Id),token);
                if(effect.Outcome is LocalAdventureOutcome {Accepted:true,Profile:{} profile})rubies=profile.Mercenary.Rubies;
            }
            catch(NotSupportedException){ }
            if(session.Snapshot.Get<LocalAccountSnapshot>()!=account)return 0;
            await Send(13,LocalAdventureModule.Materials(assets,rubies));
            count++;
        }
        // 023C7DE0 读取完整列表。切换到没有商品的角色或跨周时，用零行清掉旧表。
        if(purchase||!view.Rows.IsEmpty||prior is {View.Rows.Length:>0})
        {
            await Send(ListNotice,ListBody(view));
            count++;
        }
        Screens.AddOrUpdate(session,new(view,held));
        return count;
        ValueTask Send(ushort op,byte[] body)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,seq,body),token);
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length==6&&Screens.TryGetValue(context.Session,out var screen))
            {
                var (index,sku)=Read(packet.Body);
                var effect=await context.Session.SubmitAsync(new LocalRaidTrophyBuy(screen.View,index,sku,packet.Sequence),token);
                if(effect.Outcome is LocalRaidTrophyOutcome {Status:"Bought",Assets:{} assets})
                {
                    await Send(0,13,LocalAssetsModule.BagPacket(assets));
                    await RefreshAsync(context,packet.Sequence,token,true);
                    await Send(1,Buy,[1]);
                    return new("LocalRaidTrophyBought");
                }
            }
            await Send(1,Buy,[0,3,0]);
            await RefreshAsync(context,packet.Sequence,token);
            return new("LocalRaidTrophyRejected");
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
        }
    }
}
