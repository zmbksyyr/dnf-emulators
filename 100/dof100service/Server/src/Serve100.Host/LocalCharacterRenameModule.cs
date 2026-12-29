using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>角色改名的协议路由：替换既有路由中的改名处理器。</summary>
public static class LocalCharacterRenameModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        IFrameHandler? returnToRoster=null;
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:7})
                returnToRoster=route.Value;
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:135 or 501})yield return route;
        }
        if(returnToRoster is null)throw new InvalidOperationException("Character rename requires the return-to-roster route");
        foreach(ushort opcode in new ushort[]{135,501})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode,returnToRoster));
    }
    private sealed class Handler(ushort opcode,IFrameHandler returnToRoster):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(opcode==501)command=new LocalCharacterRenameActivateCommand(packet.Sequence,LocalCharacterRenamePackets.ReadActivate(packet.Body));
            else {var request=LocalCharacterRenamePackets.ReadRename(packet.Body);command=new LocalCharacterRenameCommand(packet.Sequence,request.Index,request.OldName,request.NewName,request.Reason);}
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalCharacterRenameOutcome??throw new ProtocolException("Character rename owner omitted its outcome");
            if(outcome.Result==LocalCharacterRenameStatus.LeaseLost)throw new ProtocolException("Character rename owner has retired");
            var body=outcome.Result is LocalCharacterRenameStatus.Activated or LocalCharacterRenameStatus.Changed?LocalCharacterRenamePackets.Accepted()
                :LocalCharacterRenamePackets.Rejected(outcome.Result==LocalCharacterRenameStatus.NameTaken?(ushort)20:opcode==135?(ushort)2:(ushort)19);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
            // 本版 S501 成功只清除角色序号，不会发 C7。沿用正常回选角的保存、清场和 S7，原生客户端再发 C8。
            if(outcome.Result==LocalCharacterRenameStatus.Activated)
                await returnToRoster.HandleAsync(packet with {Opcode=7,Body=[],Raw=[]},context,token);
            await context.RecordResultAsync("LocalCharacterRename"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {opcode,outcome.Reason,Character=outcome.Account.Selected?.Id,ClientUI="NOT_OBSERVED"}));
            return new("LocalCharacterRename"+outcome.Result,outcome.Reason);
        }
    }
}
