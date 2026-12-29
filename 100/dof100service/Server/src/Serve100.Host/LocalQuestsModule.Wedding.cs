using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalQuestsModule
{
    internal IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> WeddingRoutes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,
                Class:1,Opcode:LocalPartyWorldPackets.ChatOpcode}
                ?new(route.Key,new WeddingChat(this,route.Value)):route;
    }

    internal static string? PriestRequest(LocalCharacter? c,ReadOnlySpan<byte> body)
    {
        if(body.Length!=19||body[0] is not (2 or 3)||c is null||!LocalWeddingTrial.AtPriest(c))return null;
        var chat=LocalPartyWorldPackets.ReadChat(body);
        string text=CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetString(chat.Text);
        return text is "考验接取" or "考验交付"?text:null;
    }

    private sealed class WeddingChat(LocalQuestsModule module,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var snapshot=context.Session.Snapshot;
            if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c}
                ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                ||PriestRequest(c,packet.Body) is not {} request)
                return await inner.HandleAsync(packet,context,token);
            bool accept=request=="考验接取";
            ushort id=c.Gameplay.Quests.Cleared.ContainsKey(LocalWeddingTrial.Clear)?LocalWeddingTrial.Delivery:LocalWeddingTrial.Clear;
            if(!c.Gameplay.Quests.Cleared.ContainsKey(id)&&accept!=c.Gameplay.Quests.Active.ContainsKey(id))
                return await new Handler(module).ExecuteAsync(accept?new LocalQuestAcceptCommand(id):new LocalQuestCompleteCommand(id),
                    ((ushort)(accept?31:34),packet.Sequence),context,token);
            string hint=c.Gameplay.Quests.Cleared.ContainsKey(id)?"两项考验均已交付。"
                :accept?TrialHint(id):"请先在大司祭旁输入“考验接取”。";
            await SendTrialHint(context,packet.Sequence,"大司祭 · "+hint,token);
            return new("LocalWeddingTrialHint");
        }
    }

    private static string TrialHint(ushort id)=>id==LocalWeddingTrial.Clear
        ?"本服考验需独自通关普通地下城 5 次。剧情、活动和训练图不计。完成后在大司祭旁输入“考验交付”。"
        :"向大司祭交付 1 个心意娃娃。可开启真爱考验箱获得，或在大司祭商店用 5 个绝情娃娃兑换。";
    private static ValueTask SendTrialHint(RouteContext context,ushort sequence,string text,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
            sequence,LocalServerNoticePackets.SystemLine(text)),token);
}
