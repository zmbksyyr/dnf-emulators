using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class LocalTownStaminaModule:IFrameHandler
{
    internal static ushort Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (2 or 8 or 16)||body[2..].IndexOfAnyExcept((byte)0)>=0
            ||BinaryPrimitives.ReadUInt16LittleEndian(body)>1)throw new ProtocolException("Invalid C9 recovery option");
        return BinaryPrimitives.ReadUInt16LittleEndian(body);
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        ushort mode;
        try{mode=Read(packet.Body);}
        catch(ProtocolException){return await Reply(18,null);}
        var effect=await context.Session.SubmitAsync(new LocalStaminaCommand(mode),token);
        if(effect.Outcome is not LocalStaminaOutcome result)return await Reply(18,null);
        return await Reply(result.Error,result.Assets);

        async ValueTask<RouteResult> Reply(ushort error,LocalAssetsSnapshot? assets)
        {
            byte[] body=error==0&&assets!=null?new PacketWriter(5).U8(1).U32(checked((uint)assets.Gold)).Bytes()
                :new PacketWriter(3).U8(0).U16(error).Bytes();
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,9,packet.Sequence,body),token);
            if(error is 0 or 19)await Notify(context,packet.Sequence,100,token);
            return new(error==0?"LocalStaminaRecovered":"LocalStaminaRejected",error.ToString());
        }
    }

    internal static bool Pending(SessionSnapshot snapshot)=>snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Weakness!=null
        ||snapshot.Get<LocalStaminaClock>() is {Actor:>0};

    internal static async ValueTask PulseAsync(RouteContext context,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalStaminaCommand(),token);
        if(effect.Outcome is LocalStaminaOutcome {Error:0,Account.Selected:{} actor})
            await Notify(context,0,actor.Gameplay.Weakness?.Condition??100,token);
    }

    internal static async ValueTask LoginAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Selected.Gameplay.Weakness:{} weak} account
            ||!LocalTownStamina.InTown(snapshot,account)||weak.Seconds is <=0 or >LocalTownWeakness.Duration)return;
        await Notify(context,sequence,weak.Condition,token);
    }

    // 0344E490 读取 U8 后更新体力；N33 的虚弱演出只在失败回城时出现一次。
    private static ValueTask Notify(RouteContext context,ushort sequence,byte condition,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,4,sequence,[condition]),token);
}
