namespace Dnf100.Multiplayer;

// Invoked only by the shared owner's serial mailbox after BOTH native clears.
internal sealed class SharedDungeonSettlement
{
    private sealed class Member(MirrorPeer peer,byte slot,IReadOnlyDictionary<ushort,ushort> routes)
    {
        internal readonly MirrorPeer Peer=peer;internal readonly byte Slot=slot;internal readonly IReadOnlyDictionary<ushort,ushort> Routes=routes;
        internal byte[]? Result,Row,Card,SubmittedResult;internal NativeSettlementProjection.Reward? Reward;internal ushort[]? Layout;
        internal bool ResultPending,ResultShown,ScrollPending,ScrollReady,LayoutPending,LayoutShown,CardPending;
        internal long Started;
    }
    private Member[] members;
    private readonly HashSet<ushort> admittedActors;
    private readonly Action<object> log;
    private readonly Func<MirrorPeer,ushort,byte[],Task> reply;
    private readonly Func<MirrorPeer,IReadOnlyList<(ushort Opcode,byte[] Body)>,Task> send;
    internal SharedDungeonSettlement((MirrorPeer Peer,byte Slot,IReadOnlyDictionary<ushort,ushort> Routes)[] roster,Action<object> log,
        Func<MirrorPeer,ushort,byte[],Task>? reply=null,Func<MirrorPeer,IReadOnlyList<(ushort Opcode,byte[] Body)>,Task>? send=null)
    {
        members=roster.Select(m=>new Member(m.Peer,m.Slot,m.Routes)).ToArray();
        admittedActors=roster.Select(m=>m.Peer.Actor).ToHashSet();
        this.log=log;
        this.reply=reply??((peer,opcode,body)=>peer.Reply!(opcode,body));
        this.send=send??((peer,rows)=>peer.Send(rows));
    }
    internal bool Pending=>members.Any(m=>m.ResultPending||m.ScrollPending||m.LayoutPending||m.CardPending);
    internal void CheckDeadline(){if(members.Any(m=>(m.ResultPending||m.ScrollPending||m.LayoutPending||m.CardPending)&&Environment.TickCount64-m.Started>15000))throw new IOException("Shared native settlement receipt timed out");}
    internal async Task RemoveMember(MirrorPeer peer)
    {
        members=members.Where(member=>member.Peer!=peer).ToArray();
        await PublishReadyResults();
        await PublishReadyLayouts();
    }
    internal Task Refuse(MirrorPeer peer,ushort opcode) => reply(peer,opcode,
        opcode==71?NativeSettlementProjection.Cards([0,17,0],Cards()):[0,19,0]);

    internal async Task Request(MirrorPeer peer,ushort opcode,byte[] body)
    {
        var source=members.Single(m=>m.Peer==peer);void Start(){source.Started=Environment.TickCount64;}
        switch(opcode){
            case 46:
                byte[] native;
                try{native=NativeSettlementProjection.PlayResult(body,peer.Actor,admittedActors);}catch(InvalidDataException){await Refuse(peer,opcode);return;}
                if(source.SubmittedResult is {} frozen&&!frozen.SequenceEqual(body)){await Refuse(peer,opcode);return;}
                if(source.ResultShown){await PublishResult(source);return;}
                if(source.ResultPending)return;source.SubmittedResult=body.ToArray();source.ResultPending=true;Start();await peer.NativeCommand!(46,native);break;
            case 69:
                if(!source.ResultShown||body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await Refuse(peer,opcode);return;}if(source.ScrollPending)return;source.ScrollPending=true;Start();await peer.NativeCommand!(69,[]);break;
            case 70:
                if(!source.ScrollReady||body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await Refuse(peer,opcode);return;}if(source.LayoutShown){await reply(peer,70,Layout());return;}if(source.LayoutPending)return;source.LayoutPending=true;Start();await peer.NativeCommand!(70,[]);break;
            case 71:
                if(!source.LayoutShown||body.Length!=8||body[0]>1||body[1]!=source.Slot&&body[1]!=255||body.AsSpan(2).IndexOfAnyExcept((byte)0)>=0){await Refuse(peer,opcode);return;}if(source.CardPending)return;source.CardPending=true;Start();await peer.NativeCommand!(71,[body[0],0,0,0,0,0,0,0]);break;
            default:throw new InvalidOperationException("Unknown shared settlement command");
        }
    }
    internal async Task<bool> Native(MirrorPeer peer,byte classification,ushort opcode,byte[] body)
    {
        var source=members.Single(m=>m.Peer==peer);
        if(classification==0&&opcode==34){if(!source.ResultPending)throw new InvalidDataException("Unowned native play result");source.Row=NativeSettlementProjection.ResultRow(body,peer.Actor);source.Result=body;return true;}
        if(classification==0&&opcode==35){
            if(!source.ResultPending||source.Result is null)throw new InvalidDataException("Unowned native clear reward");source.Reward=NativeSettlementProjection.Rewards(body,source.Routes);
            await PublishReadyResults();return true;
        }
        if(classification!=1||opcode is not (69 or 70 or 71))return false;
        if(body.Length==0||body[0]>1)throw new InvalidDataException("Native settlement acknowledgement differs");
        if(opcode==69){if(!source.ScrollPending)throw new InvalidDataException("Unowned native scroll acknowledgement");source.ScrollPending=false;source.ScrollReady=body[0]==1;await reply(peer,69,body);return true;}
        if(opcode==70){
            if(!source.LayoutPending)throw new InvalidDataException("Unowned native layout acknowledgement");if(body[0]!=1){source.LayoutPending=false;await reply(peer,70,body);return true;}source.Layout=NativeSettlementProjection.Layout(body);
            await PublishReadyLayouts();return true;
        }
        // The native ten-second free-card timer may also publish N71. Accept
        // it only inside this member's admitted, already displayed card phase.
        if(!source.LayoutShown)throw new InvalidDataException("Unowned native card acknowledgement");var card=NativeSettlementProjection.Card(body,source.Slot);source.Card=card.Row;source.CardPending=false;
        foreach(var member in members.Where(m=>m.LayoutShown))await reply(member.Peer,71,NativeSettlementProjection.Cards(member==source?card.Header:new byte[]{1},Cards()));
        log(new{kind="shared-diagnostic-settlement-card",member=peer.Actor,slot=source.Slot,accepted=card.Header[0]==1,free=card.Row[0]!=255,paid=card.Row[1]!=255});return true;
    }
    private async Task PublishReadyResults()
    {
        if(members.Any(m=>m.Reward is null)||members.All(m=>m.ResultShown))return;
        foreach(var member in members.Where(m=>!m.ResultShown))
        {member.ResultPending=false;member.ResultShown=true;await PublishResult(member);}
        log(new{kind="shared-diagnostic-settlement-results",members=members.Select(m=>m.Peer.Actor).ToArray()});
    }
    private async Task PublishReadyLayouts()
    {
        if(members.Any(m=>m.Layout is null)||members.All(m=>m.LayoutShown))return;
        var layout=Layout();
        foreach(var member in members.Where(m=>!m.LayoutShown))
        {member.LayoutPending=false;member.LayoutShown=true;await reply(member.Peer,70,layout);}
    }
    private byte[] Layout()=>NativeSettlementProjection.Layout(members.Select(m=>(m.Slot,m.Layout!)).ToArray());
    private Task PublishResult(Member member) => send(member.Peer,
        [(34,NativeSettlementProjection.Results(member.Result!,members.Select(m=>m.Row!))),
         (35,NativeSettlementProjection.Rewards(member.Reward!,members.Select(m=>(m.Slot,m.Reward!)).ToArray()))]);
    private (byte Slot,byte[]? Row)[] Cards()=>members.Select(m=>(m.Slot,m.Card)).ToArray();
}
