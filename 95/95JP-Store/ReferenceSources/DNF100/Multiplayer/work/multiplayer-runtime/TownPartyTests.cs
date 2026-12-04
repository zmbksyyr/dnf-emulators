using System.Buffers.Binary;
using System.Text.Json;
namespace Dnf100.Multiplayer;
internal static class TownPartyTests
{
    internal static async Task Run()
    {
        await VerifyInvitationSurvivesTownMove();
        var hub=new TownMirror(["54/1","31/1"],_=>{},enablePeerMenu:true,enableInvitations:true,enableParties:true);
        var packets=new Dictionary<Guid,List<(bool Ack,ushort Op,byte[] Body)>>();
        MirrorPeer Make(){var id=Guid.NewGuid();var rows=new List<(bool,ushort,byte[])>();packets[id]=rows;var p=new MirrorPeer(id,b=>{rows.AddRange(b.Select(r=>(false,r.Opcode,r.Body.ToArray())));return Task.CompletedTask;});p.Reply=(o,b)=>{rows.Add((true,o,b.ToArray()));return Task.CompletedTask;};return p;}
        async Task Scene(MirrorPeer p,ushort actor){await hub.Add(p);await hub.Server(p,0,2,TownMirrorTests.Profile(actor));await hub.Server(p,0,23,TownMirrorTests.Placement(actor,54,1));await hub.Server(p,0,24,TownMirrorTests.ActorList(actor,54,1));}
        byte[] Request(ushort target,byte mode=0){var b=new byte[mode==1?11:13];BinaryPrimitives.WriteUInt16LittleEndian(b,target);b[2]=mode;return b;}
        byte[] Answer(ushort source,byte mode=0,bool refusal=false){var b=new byte[refusal?9:7];BinaryPrimitives.WriteUInt16LittleEndian(b,source);b[2]=mode;if(refusal)b[7]=0x85;return b;}
        var a=Make();var b=Make();var c=Make();var d=Make();var e=Make();
        foreach(var (p,actor) in new[]{(a,(ushort)1),(b,(ushort)2),(c,(ushort)3),(d,(ushort)4),(e,(ushort)5)})await Scene(p,actor);
        if(!await hub.Request(a,10,Request(2)))throw new Exception("Accepted invitation command leaked to native handler");
        int inviteNotices=packets[b.Id].Count(r=>!r.Ack&&r.Op==7);
        if(!await hub.Request(a,10,Request(2))||packets[b.Id].Count(r=>!r.Ack&&r.Op==7)!=inviteNotices||packets[a.Id].Last() is not {Ack:true,Op:10,Body:[1]})throw new Exception("Duplicate invite opened a second popup or leaked to native");
        if(!await hub.Request(b,11,Answer(1)))throw new Exception("Party acceptance leaked to native handler");
        if(!await hub.Request(b,11,Answer(1))||packets[b.Id].Last().Body[0]!=0)throw new Exception("Retired invitation was not rejected locally");
        if(await hub.Request(b,11,Answer(1,3))||await hub.Request(a,10,Request(2,3)))throw new Exception("Other peer modes were intercepted");
        var two=packets[a.Id].Last(r=>!r.Ack&&r.Op==9).Body;Parse(two,[1,2],0);
        foreach(var member in new[]{a,b})
        {
            var roster=packets[member.Id].FindLastIndex(r=>r.Op==9);
            if(packets[member.Id][roster+1] is not {Op:153,Body:[2,1,0,100,0,0,0,2,0,100,0,1,0]})
                throw new Exception("Native party status rows did not follow the roster");
        }
        await hub.Server(a,0,153,[1,1,0,63,0,0,0,0]);
        await hub.Server(b,0,153,[1,2,0,0,0,0,1,0]);
        int observerFrames=packets[e.Id].Count;
        if(!await hub.Request(a,166,[])||packets[a.Id].Last() is not {Op:153,Body:[2,1,0,63,0,0,0,2,0,0,0,1,1]}||
            await hub.Request(e,166,[])||packets[e.Id].Count!=observerFrames)
            throw new Exception("Party realtime request lost native member state or escaped its roster");
        var missingTitleLength=two[..14].Concat(two[18..]).ToArray();bool legacyRejected=false;
        try{Parse(missingTitleLength,[1,2],0);}catch(Exception){legacyRejected=true;}
        if(!legacyRejected)throw new Exception("v8's missing title length regressed undetected");
        if(!packets[b.Id].Any(r=>r.Ack&&r.Op==11&&r.Body.SequenceEqual(new byte[]{1,1,0,0})))throw new Exception("Party acceptance did not succeed");
        await hub.Request(a,10,Request(3));await hub.Request(c,11,Answer(1));
        await hub.Request(a,10,Request(4));await hub.Request(d,11,Answer(1));Parse(packets[d.Id].Last(r=>r.Op==9).Body,[1,2,3,4],0);
        await hub.Request(b,10,Request(5));if(packets[b.Id].Last().Body[0]!=0)throw new Exception("Nonleader invited a fifth actor");
        await hub.Request(a,10,Request(5));if(packets[a.Id].Last().Body[0]!=0)throw new Exception("Party capacity exceeded");
        var chat=new byte[16];chat[0]=2;BinaryPrimitives.WriteInt32LittleEndian(chat.AsSpan(7),3);"ABC"u8.CopyTo(chat.AsSpan(11));int outside=packets[e.Id].Count;
        await hub.Request(a,17,chat);if(packets[e.Id].Count!=outside||!new[]{a,b,c,d}.All(p=>packets[p.Id].Last().Op==12))throw new Exception("Party chat leaked outside membership");
        // A town transition must hide the world sprite without removing the
        // native party actor or its reliable-UDP membership.
        int beforeMove=packets[b.Id].Count;
        await hub.Request(a,36,new byte[24]);
        await hub.Server(a,0,23,TownMirrorTests.Placement(1,31,1));
        if(packets[b.Id].Skip(beforeMove).Any(r=>r.Op==6)||!packets[b.Id].Skip(beforeMove).Any(r=>r.Op==23&&BinaryPrimitives.ReadUInt32LittleEndian(r.Body.AsSpan(2))==31))throw new Exception("Party actor was deleted on a town transition");
        await hub.Server(a,0,24,TownMirrorTests.ActorList(1,31,1));
        await hub.Server(b,0,23,TownMirrorTests.Placement(2,31,1));
        int arrivingFrames=packets[b.Id].Count;
        await hub.Server(b,0,24,TownMirrorTests.ActorList(2,31,1));
        var restored=packets[b.Id].Skip(arrivingFrames).ToArray();
        if(!restored.Any(r=>r.Op==23&&BinaryPrimitives.ReadUInt16LittleEndian(r.Body)==1)||
            restored.Last() is not {Op:153}||restored.Any(r=>r.Op==6))
            throw new Exception("The later party member did not get the earlier member in its rebuilt scene");
        await hub.Server(a,0,23,TownMirrorTests.Placement(1,54,1));
        await hub.Server(a,0,24,TownMirrorTests.ActorList(1,54,1));
        await hub.Server(b,0,23,TownMirrorTests.Placement(2,54,1));
        await hub.Server(b,0,24,TownMirrorTests.ActorList(2,54,1));
        if(!await hub.Request(a,15,[])||packets[a.Id].Last().Body[0]!=0)throw new Exception("Independent solo dungeon path was not guarded");
        await hub.Request(b,121,[2]);Parse(packets[c.Id].Last(r=>r.Op==9).Body,[1,2,3,4],0);
        await hub.Request(a,121,[2]);Parse(packets[b.Id].Last(r=>r.Op==9).Body,[1,2,3,4],2);
        int beforeKick=packets[d.Id].Count;
        await hub.Request(b,14,[3]);
        if(packets[b.Id].Last() is not {Ack:true,Op:14,Body:[0,..]} || packets[d.Id].Count!=beforeKick)
            throw new Exception("A denied kick published a notice");
        await hub.Request(c,14,[3]);Parse(packets[b.Id].Last(r=>r.Op==9).Body,[1,2,3],2);
        var kick=packets[d.Id].Skip(beforeKick).Where(r=>r.Op is 9 or 10 or 14).ToArray();
        if(kick.Length!=2 || kick[0] is not {Ack:false,Op:10,Body:[3,0]} || kick[1] is not {Ack:false,Op:9} ||
            packets.Where(p=>p.Key!=d.Id).Any(p=>p.Value.Any(r=>!r.Ack&&r.Op==10)))
            throw new Exception("The old slot kick notice must reach only its target before roster removal");
        if(packets[d.Id].Last(r=>r.Op==9).Body[9]!=3)throw new Exception("Kicked actor retained party");
        await hub.Request(c,13,[]);Parse(packets[a.Id].Last(r=>r.Op==9).Body,[1,2],0);
        if(packets[c.Id].Any(r=>!r.Ack&&r.Op==10))throw new Exception("Voluntary departure published a kick notice");
        ushort oldParty=BinaryPrimitives.ReadUInt16LittleEndian(packets[a.Id].Last(r=>r.Op==9).Body.AsSpan(4));
        await hub.Remove(b);Parse(packets[a.Id].Last(r=>r.Op==9).Body,[1],0);
        await hub.Request(a,10,Request(5));var replacement=Make();await Scene(replacement,5);await hub.Request(replacement,11,Answer(1));if(packets[replacement.Id].Last().Body[0]!=0)throw new Exception("Replacement accepted retired session invitation");
        await hub.Request(replacement,10,Request(1));await hub.Request(a,11,Answer(5));Parse(packets[a.Id].Last(r=>r.Op==9).Body,[1,5],0);
        if(BinaryPrimitives.ReadUInt16LittleEndian(packets[a.Id].Last(r=>r.Op==9).Body.AsSpan(4))!=oldParty)throw new Exception("Reinvitation replaced the party identity");
        await hub.Request(a,13,[]);
        await hub.Request(a,10,Request(3));await hub.Request(c,11,Answer(1,refusal:true));if(packets[a.Id].Last().Op!=8||packets[a.Id].Last().Ack)throw new Exception("Party refusal feedback absent");
        await hub.Request(a,10,Request(3,1));int refusingFrames=packets[c.Id].Count;
        if(!await hub.Request(c,11,Answer(1,1,true))||packets[c.Id].Count!=refusingFrames||packets[a.Id].Last() is not {Ack:false,Op:16}||!packets[a.Id].Last().Body.SequenceEqual(new byte[2]))throw new Exception("Trade refusal opened a window or omitted cancellation");
        int cancelledFrames=packets[a.Id].Count;
        await hub.Request(c,11,Answer(1,1));
        if(packets[a.Id].Count!=cancelledFrames||!packets[c.Id].Last().Body.SequenceEqual(new byte[]{0,19,0,1}))throw new Exception("Retired trade invitation was accepted or reported as a party failure");
        if(!await hub.Request(a,10,Request(3,1))||!await hub.Request(c,11,Answer(1,1))||!packets[c.Id].Last().Body.SequenceEqual(new byte[]{0,19,0,1}))throw new Exception("Unsupported trade acceptance was not rejected with trade mode");
        Console.WriteLine(JsonSerializer.Serialize(new{townPartyPassed=true,native100SnapshotContract=true,emptyTitleLengthRequired=true,legacyMissingTitleRejected=true,acceptance=true,capacityFour=true,leaderAuthority=true,stableSlots=true,partyChatIsolation=true,partyActorRetainedAcrossTown=true,leaveKickDisconnect=true,generationBoundInvites=true,refusalFeedback=true,independentDungeonGuard=true,sharedDungeonImplemented=false,tradeCommitImplemented=false}));
    }

    private static async Task VerifyInvitationSurvivesTownMove()
    {
        var mirror=new TownMirror(["38/0","54/1"],_=>{},enablePeerMenu:true,enableInvitations:true,enableParties:true,
            townDirectory:new NativeTownDirectory());
        var recipientNotices=new List<(ushort Opcode,byte[] Body)>();
        var replies=new List<(ushort Opcode,byte[] Body)>();
        var inviter=new MirrorPeer(Guid.NewGuid(),_=>Task.CompletedTask){Reply=(_,_)=>Task.CompletedTask};
        var recipient=new MirrorPeer(Guid.NewGuid(),messages=>{recipientNotices.AddRange(messages);return Task.CompletedTask;})
        {Reply=(opcode,body)=>{replies.Add((opcode,body));return Task.CompletedTask;}};
        using var first=Login(1);
        using var second=Login(2);
        inviter.SharedDungeonLogin=first;recipient.SharedDungeonLogin=second;
        await Initialize(inviter,1);await Initialize(recipient,2);
        await mirror.Request(inviter,10,[2,0,0,0,0,0,0,0,0,0,0,0,0]);
        if(!recipientNotices.Any(message=>message is (7,[1,0,0,..])))
            throw new InvalidDataException("The same-room invitation did not reach its recipient");
        recipientNotices.Clear();
        await mirror.Server(inviter,0,23,TownMirrorTests.Placement(1,54,1));
        await mirror.Server(inviter,0,24,TownMirrorTests.ActorList(1,54,1));
        if(recipientNotices.Any(message=>message.Opcode==6)||
           !recipientNotices.Any(message=>message.Opcode==23&&message.Body[2]==54))
            throw new InvalidDataException("The inviter was removed from the remote client's object table during travel");
        await mirror.Request(recipient,11,[1,0,0,0,0,0,0]);
        if(!replies.Any(reply=>reply is (11,[1,..]))||!recipientNotices.Any(message=>message.Opcode==9))
            throw new InvalidDataException("The moved inviter could not finish the pending party request");

        async Task Initialize(MirrorPeer peer,ushort actor)
        {
            await mirror.Add(peer);
            await mirror.Server(peer,0,2,TownMirrorTests.Profile(actor));
            await mirror.Server(peer,0,23,TownMirrorTests.Placement(actor,38,0));
            await mirror.Server(peer,0,24,TownMirrorTests.ActorList(actor,38,0));
        }
        static LauncherLoginBinding Login(byte mid)
        {
            var login=new LauncherLoginBinding(mid,[1],(_,_)=>Task.FromResult<LauncherSession?>(null));
            login.CheckClientIdentity(1,[1,0,0,0,(byte)('0'+mid)]);
            login.CheckNativeLogin([1,0,0,0,0,mid,0,0,0,0,0,0,0]);
            return login;
        }
    }

    // Independent consumer follows the 100 EXE reader's consumption order,
    // including the zero-effect trailer, rather than roundtripping a writer.
    private static void Parse(byte[] body,ushort[] actors,byte leader)
    {
        using var r=new BinaryReader(new MemoryStream(body));
        void Eq(long a,long b){if(a!=b)throw new Exception($"100 party field mismatch: {a}/{b} at {r.BaseStream.Position}");}
        Eq(r.ReadUInt16(),1);Eq(r.ReadUInt16(),9999);if(r.ReadUInt16()<0x6000)throw new Exception("Invalid model key");
        Eq(r.ReadByte(),1);Eq(r.ReadByte(),11);Eq(r.ReadByte(),0);Eq(r.ReadByte(),0);Eq(r.ReadByte(),0);Eq(r.ReadByte(),0);
        Eq(r.ReadByte(),1);Eq(r.ReadByte(),0);
        // RVA 340741c invokes the string reader, not a local text-copy helper.
        // That reader's RVA 4fb420e consumes this length even for default text.
        Eq(r.ReadUInt32(),0);Eq(r.ReadByte(),11);Eq(r.ReadByte(),4);
        Eq(r.ReadUInt32(),0);Eq(r.ReadByte(),0);Eq(r.ReadUInt16(),0);Eq(r.ReadByte(),0);Eq(r.ReadByte(),0);Eq(r.ReadUInt16(),0);
        if(r.ReadBytes(13).Any(b=>b!=0))throw new Exception("Metadata tail differs");
        Eq(r.ReadByte(),actors.Length);foreach(ushort actor in actors){byte slot=r.ReadByte();if(slot>=4)throw new Exception("Invalid slot");Eq(r.ReadUInt16(),actor);if(r.ReadBytes(10).Any(b=>b!=0))throw new Exception("Unverified transport state fabricated");}
        Eq(r.ReadByte(),0);Eq(r.ReadByte(),11);Eq(r.ReadByte(),leader);if(r.ReadBytes(8).Any(b=>b!=0))throw new Exception("Flags differ");Eq(r.ReadUInt32(),0);Eq(r.ReadByte(),0);Eq(r.BaseStream.Position,body.Length);Eq(body.Length,61+13*actors.Length);
    }
}
