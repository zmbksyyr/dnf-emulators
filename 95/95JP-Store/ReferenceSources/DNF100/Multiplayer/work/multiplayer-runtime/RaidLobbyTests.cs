using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class RaidLobbyTests
{
    private sealed record Packet(bool Ack,ushort Op,byte[] Body);
    internal static async Task Run()
    {
        RaidClient100WireTests.Run();
        var hub=new TownMirror(["57/1"],_=>{},enableRaidLobbyDiagnostics:true);
        var rows=new Dictionary<Guid,List<Packet>>();
        var b=await Add(5,1906110602);var c=await Add(6,1906110603);var real=await Add(1,10001);
        Check(rows[b.Id].Count(r=>r is {Op:1220,Body:[0]})==1&&rows[real.Id].All(r=>r.Op!=1220),
            "CN100 initializes the ESC menu exactly once for a selected raid actor");
        Check(rows[b.Id].Any(r=>r is {Op:577,Body:[0,0,0,0]}),"An empty raid directory must be published on entry");
        Reset();await hub.Request(b,659,[0,2]);Check(rows[b.Id].First() is {Ack:true,Op:659,Body:[1]},"Native waiting registration accepted");
        Check(rows[b.Id].Any(r=>r is {Op:579,Body:[1,0,5,0,2,0,0,0]}),"100 waiting rows include their three extra bytes");
        Check(rows[c.Id] is [{Op:580},{Op:579,Body:[1,0,5,0,2,0,0,0]}],"Existing observers need the full waiting snapshot after a new registration");
        var a=await Add(3,1906110601);
        Check(rows[a.Id].Any(r=>r is {Op:579,Body:[1,0,5,0,2,0,0,0]}),"Late arrival must see an already waiting applicant");
        Reset();await hub.Request(b,659,[0,2]);
        Check(rows[b.Id] is [{Ack:true,Op:659,Body:[1]},{Op:577,Body:[0,0,0,0]},{Op:579,Body:[1,0,5,0,2,0,0,0]}]&&
              rows[c.Id].Count==0,"Reopening recruitment should refresh the directory without registering twice");
        byte[] create=RaidClient100Wire.BuildCreate(new(2,"WireProbe",0,0,0,7));
        Reset();await hub.Request(real,656,create);Check(rows[real.Id].Single().Body[0]==0,"Real actor must not enter isolated adapter");
        Reset();await hub.Request(a,656,create);
        Check(rows[a.Id].Select(r=>(r.Ack,r.Op)).SequenceEqual(new[]{(false,(ushort)577),(false,(ushort)578),(false,(ushort)578),(true,(ushort)656)}),"Record and members must precede creation ACK");
        uint key=BinaryPrimitives.ReadUInt32LittleEndian(rows[a.Id][^1].Body.AsSpan(1));
        Check(key==0x012d0001,"Native group/channel key order");
        Check(rows[b.Id].Count==2&&!rows[b.Id].Any(r=>r.Op==578&&Op(r)==3),"Observer must not enter another raid");
        Check(rows[real.Id].Count==0,"Real actor must not receive diagnostic records");
        Reset();await hub.Request(a,659,[0,2]);
        Check(rows[a.Id] is [{Ack:true,Op:659,Body:[1]},{Op:577},{Op:578},{Op:579}]&&Roster(a).Body[8]==1&&
              rows[b.Id].Count==0,"A member reopening recruitment should retain the same raid roster");
        byte[] seats=[0,2,1,0,1,0,1,0];
        Check(TownMirror.PrepareRaidSquads(seats,3,true) is [1,2,1,2,1,2,1,2]&&seats[0]==0&&
              TownMirror.PrepareRaidSquads([0],4,false) is null&&
              TownMirror.PrepareRaidSquads([1,1,1,1,1],3,true) is null,
              "Late raid start fills only vacant seats without changing assigned squads or exceeding capacity");
        var query=new byte[21];query[9]=2;query[13]=4;"wire"u8.CopyTo(query.AsSpan(17));
        Reset();await hub.Request(c,825,query);
        var result=rows[c.Id].Single();
        Check(result is {Ack:false,Op:743}&&BinaryPrimitives.ReadUInt32LittleEndian(result.Body)==1&&
            BinaryPrimitives.ReadUInt32LittleEndian(result.Body.AsSpan(8))==1&&
            BinaryPrimitives.ReadUInt32LittleEndian(result.Body.AsSpan(12))==key&&result.Body[^6]==1&&
            result.Body.AsSpan(result.Body.Length-5).IndexOfAnyExcept((byte)0)<0,
            "CN100 search returns the matching raid and a five-byte summary for its member");
        query[1]=50;Reset();await hub.Request(c,825,query);
        Check(rows[c.Id].Single().Body.SequenceEqual(new byte[]{1,0,0,0,1,0,0,0,0,0,0,0}),
            "A page beyond the end returns the real total and an empty page");
        Reset();await hub.Request(c,825,[1]);Check(rows[c.Id].Count==0,"Closing search does not create another result");
        Reset();await hub.Request(c,RaidApplication100.Apply,RaidApplication100.Request(key));
        Check(rows[a.Id] is [{Op:2} identity,{Op:RaidApplication100.Notice,Body.Length:78} applicant]&&identity.Body.SequenceEqual(c.Profile!)&&
            BinaryPrimitives.ReadUInt16LittleEndian(applicant.Body)==c.Actor&&applicant.Body[4]==45&&applicant.Body[5]==1&&
            BinaryPrimitives.ReadUInt16LittleEndian(applicant.Body.AsSpan(16))==100&&applicant.Body[20]==65&&applicant.Body[51]==0&&rows[c.Id].Single() is {Ack:true,Body:[1]},
            "A recruitment application must add a named entry to the leader's application list");
        Reset();await hub.Request(c,RaidApplication100.Apply,RaidApplication100.Request(key));
        Check(rows[a.Id].Count==0&&rows[c.Id].Single() is {Ack:true,Body:[1]},
            "Retrying a pending list application must not duplicate the captain's row");
        var withdraw=RaidApplication100.Request(key);withdraw[^1]=1;
        Reset();await hub.Request(b,RaidApplication100.Apply,withdraw);
        Check(rows[a.Id].Count==0,"Only the applicant can withdraw a pending row");
        Reset();await hub.Request(c,RaidApplication100.Apply,withdraw);
        Check(rows[a.Id].Single() is {Op:745,Body.Length:78} removal&&removal.Body[51]==1,
            "The original client's withdrawal must remove its pending application");
        Reset();await hub.Request(a,11,Answer(c.Actor,0));
        Check(rows[a.Id].Single().Body[0]==0,"The captain cannot accept a withdrawn application");
        Reset();await hub.Request(c,RaidApplication100.Apply,RaidApplication100.Request(key));
        Reset();await hub.Request(c,10,Invitation(a.Actor,0));
        Check(rows[a.Id].Count==0&&rows[c.Id].Single() is {Ack:true,Body:[0,19,0,10]},
            "A list application cannot serve as an unrelated direct invitation");
        Reset();await hub.Request(a,11,Answer(c.Actor,1));
        Check(rows[a.Id].Any(r=>r.Op==RaidApplication100.Notice&&r.Body[51]==1)&&rows[a.Id].Last() is {Ack:true,Op:11}&&
            !rows[a.Id].Any(r=>r.Op==578),"Refusing a list application must clear its row without admitting the applicant");
        Reset();await hub.Request(a,11,Answer(c.Actor,0));Check(rows[a.Id].Single().Body[0]==0,"A refused list application cannot join");
        Reset();Check(await hub.Request(a,656,RaidClient100Wire.BuildCreate(new(2,"Native",1,0,0,7)))&&rows[a.Id].Single().Body[0]==0,"Native single-player creation cannot replace an active compatibility lobby");
        Reset();await hub.Request(a,656,create);Check(rows[a.Id].Single().Body[0]==0,"Repeated creation must not allocate another raid");

        await Invite(a,b,123);Reset();await hub.Request(b,11,Answer(3,124));
        Check(rows[b.Id].Single().Body[0]==0,"Wrong invitation token cannot join");
        Reset();await hub.Request(c,11,Answer(3,0));
        Check(rows[c.Id].Single().Body[0]==0,"An uninvolved player cannot consume another player's zero-valued decision");
        Reset();await hub.Request(b,11,Answer(3,0));
        Check(Roster(a).Body[8]==2&&Roster(b).Body[8]==2,"Accepted members must receive identical rosters");
        Check(Roster(a).Body.SequenceEqual(Roster(b).Body),"Member order must match");
        Check(rows[a.Id].Any(r=>r is {Op:580,Body:[1,5,0]}),"Joining removes the actor from the waiting directory");
        Reset();await hub.Request(b,11,Answer(3,123));Check(rows[b.Id].Single().Body[0]==0,"Accepted invitation cannot replay");
        Reset();await hub.Request(b,657,RaidClient100Wire.BuildLeave(3));Check(rows[b.Id].Single().Body[0]==0,"A member cannot kick the leader");

        Reset();await hub.Request(c,10,Invitation(b.Actor,1299));
        Check(rows[a.Id] is [{Op:2},{Op:7}]&&rows[b.Id].Count==0&&rows[c.Id].Last() is {Ack:true,Op:10,Body:[1]},
            "Applying through a member must notify the current raid leader");
        Reset();await hub.Request(c,RaidApplication100.Apply,RaidApplication100.Request(key));
        Check(rows[a.Id].Count==0&&rows[c.Id].Single() is {Ack:true,Body:[0,19,0]},
            "The list must preserve a direct application awaiting the leader's decision");
        Reset();await hub.Request(a,11,Answer(6,1300));
        Check(rows[a.Id].Single() is {Ack:true,Op:11,Body:[0,19,0,10]}&&rows[c.Id].Count==0,
            "An application accepts no mismatching nonzero reply");
        Reset();await hub.Request(a,11,Answer(6,0));
        Check(rows[a.Id].Last() is {Ack:true,Op:11,Body:[1,6,0,10]}&&Roster(c).Body[8]==3&&
            rows[c.Id].Any(packet=>packet.Op==8&&BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(3))==1299)&&
            Roster(a).Body.SequenceEqual(Roster(c).Body)&&Roster(b).Body.SequenceEqual(Roster(c).Body),
            "The current leader can accept an application with a zero reply");
        Reset();await hub.Request(a,11,Answer(6,0));
        Check(rows[a.Id].Single().Body[0]==0,"A zero reply cannot replay a consumed application");
        await hub.Request(c,657,RaidClient100Wire.BuildLeave(6));

        Reset();await hub.Request(b,661,RaidClient100Wire.BuildManagement(new(0,3,1)));Check(rows[b.Id].Single().Body[0]==0,"Nonleader cannot assign a squad");
        Reset();await hub.Request(a,661,RaidClient100Wire.BuildManagement(new(0,5,2)));
        Check(rows[a.Id].Last() is {Ack:true,Op:661,Body:[1]}&&Squad(Roster(b).Body,5)==2,"Native squad byte must be published to all members");
        Reset();await hub.Request(a,661,RaidClient100Wire.BuildManagement(new(0,5,3)));Check(rows[a.Id].Single().Body[0]==0,"Fiendwar only has two four-person squads");
        await Invite(a,c,300);await Invite(c,a,301);Reset();await hub.Request(a,661,RaidClient100Wire.BuildManagement(new(1,5,0)));
        Check(rows[a.Id].Last() is {Ack:true,Op:661,Body:[1]},"Leader can transfer management");
        Reset();await hub.Request(c,11,Answer(3,300));Check(rows[c.Id].Single().Body[0]==0,"Leadership transfer invalidates old invitations");
        Reset();await hub.Request(a,11,Answer(6,0));Check(rows[a.Id].Single().Body[0]==0,"Former leader cannot accept an application with zero");
        await hub.Request(b,661,RaidClient100Wire.BuildManagement(new(1,3,0)));
        await Invite(c,a,302);await hub.Request(c,7,[]);await Select(c,6);Reset();
        await hub.Request(a,11,Answer(6,0));Check(rows[a.Id].Single().Body[0]==0,"Reselecting the applicant invalidates the pending application");
        await Invite(c,a,303);var replacement=await Add(6,1906110603);Reset();
        await hub.Request(a,11,Answer(6,0));Check(rows[a.Id].Single().Body[0]==0,"A replacement connection cannot inherit the old application");
        await hub.Remove(c);c=replacement;
        Reset();await hub.Request(a,662,RaidClient100Wire.BuildModification(new(2,"Updated",5)));
        Check(rows[a.Id].Last() is {Ack:true,Op:662,Body:[1]},"Leader can change recruitment title and roles");
        foreach(byte mode in new byte[]{0,1,2})
        {
            Reset();await hub.Request(c,1353,RaidClient100Wire.BuildInformation(new(mode,key)));
            var info=rows[c.Id].Single();Check(info.Ack&&info.Op==1353&&info.Body[0]==1&&info.Body[1]==mode&&BinaryPrimitives.ReadUInt32LittleEndian(info.Body.AsSpan(2))==key,"Information must echo query mode and key");
            if(mode==1)Check(info.Body[6]==2&&info.Body.Length==7+2*71,"Member information uses 100's extended member size");
            else Check(System.Text.Encoding.ASCII.GetString(info.Body,14,7)=="Updated","Record information must contain updated title");
        }
        Reset();await hub.Request(c,1353,RaidClient100Wire.BuildInformation(new(2,key+100)));
        Check(rows[c.Id].Single().Body.SequenceEqual(new byte[]{0,21,0,2}.Concat(BitConverter.GetBytes(key+100))),"Information failure must retain mode and key");

        await Invite(a,c,125);Reset();await hub.Request(c,11,Answer(3,125,true));
        Check(rows[a.Id] is [{Ack:false,Op:8,Body:[6,0,10,..]}]&&rows[c.Id].Count==0,"Decline closes initiator prompt without success opening");
        Reset();await hub.Request(c,11,Answer(3,125));Check(rows[c.Id].Single().Body[0]==0,"Declined invitation cannot replay");

        Reset();await hub.Request(c,RaidApplication100.Apply,RaidApplication100.Request(key));
        Reset();await hub.Request(a,657,RaidClient100Wire.BuildLeave(5));
        Check(rows[b.Id].Any(r=>r is {Ack:true,Op:657,Body:[1,1]})&&!rows[a.Id].Any(r=>r.Ack&&r.Op==657),"Kick closes only the target's raid window");
        Check(Roster(a).Body[8]==1,"Leader roster must remove kicked actor");
        Reset();await hub.Request(a,11,Answer(c.Actor,0));
        Check(Roster(a).Body[8]==2&&Roster(c).Body[8]==2,
            "Another member leaving must preserve a pending application to the same captain");
        await hub.Request(c,657,RaidClient100Wire.BuildLeave(c.Actor));
        await Invite(a,b,126);await hub.Request(b,11,Answer(3,126));
        Reset();await hub.Request(a,657,RaidClient100Wire.BuildLeave(3));
        Check(Roster(b).Body[8]==1&&rows[a.Id].Any(r=>r is {Ack:true,Op:657,Body:[1,0]}),"Self leave must preserve and transfer remaining raid");
        Reset();Check(await hub.Request(a,13,new byte[8])&&rows[a.Id].First() is {Ack:true,Op:13,Body:[1]}&&
            rows[a.Id].Any(r=>r.Op==577),"After native self-leave cleanup the client needs the current recruitment directory");
        Check(!await hub.Request(a,13,new byte[8]),"Only the companion leave command belongs to the raid gateway");
        await Invite(b,c,127);await hub.Request(c,11,Answer(5,127));Check(Roster(c).Body[8]==2,"Successor must be able to recruit");

        // Replacing a connection must not leave the former selected actor in
        // the member list, and old cleanup must not remove the replacement.
        Reset();var b2=await Add(5,1906110602);
        Check(Roster(c).Body[8]==1,"Native takeover retires old membership");
        await Invite(c,b2,128);await hub.Request(b2,11,Answer(6,128));
        Reset();await hub.Remove(b);await hub.Request(c,658,[]);
        Check(rows[c.Id].Last() is {Ack:true,Op:658,Body:[0,19,0]},"Lobby creation must not masquerade as battle admission");
        Reset();await hub.Request(b2,7,[]);Check(Roster(c).Body[8]==1,"Return to selection removes only its current membership");
        Reset();await hub.Request(c,657,RaidClient100Wire.BuildLeave(6));
        Check(rows[c.Id].Any(r=>r.Op==578&&Op(r)==1),"Last leave removes recruitment record");

        var native=await Add(7,1906110604);byte[] single=RaidClient100Wire.BuildCreate(new(2,"Native",1,0,0,7));
        Check(!await hub.Request(native,656,single),"Native single-player request must retain its owner");
        await hub.Server(native,1,656,[1,10,0,0,0]);Reset();await hub.Request(native,656,create);
        Check(rows[native.Id].Single().Body[0]==0,"Native raid member cannot join a second lobby");
        foreach(var peer in new[]{a,b2,c,real,native})await hub.Remove(peer);
        Console.WriteLine(JsonSerializer.Serialize(new{raidLobbyPassed=true,reference="servers5a9/b113652",nativeGroupChannelKey=true,recordBeforeCreateAck=true,tokenOwnership=true,inviteReplayRejected=true,zeroApplicationAcceptance=true,oldApplicationRejectedAfterReselect=true,oldApplicationRejectedAfterTakeover=true,oldApplicationRejectedAfterLeaderTransfer=true,kickTargetsRecipientOnly=true,leaderTransfer=true,squadAssignment=true,queryModes=3,renameRecruitment=true,waitingDirectory=true,nativeSessionTakeover=true,selectionCleanup=true,nativeSinglePlayerPreserved=true,nativeExeVerified=false,battleVerified=false,publicEnabled=false}));
        await VerifyOrdinary();

        async Task<MirrorPeer> Add(ushort actor,uint mid)
        {
            var id=Guid.NewGuid();var packets=new List<Packet>();rows.Add(id,packets);
            var peer=new MirrorPeer(id,batch=>{packets.AddRange(batch.Select(r=>new Packet(false,r.Opcode,r.Body)));return Task.CompletedTask;})
            {Reply=(op,body)=>{packets.Add(new(true,op,body));return Task.CompletedTask;},NativeRoutingKey=mid,NativeChannelType=45,RaidChannel=new(1,45)};
            await hub.Add(peer);await Select(peer,actor);return peer;
        }
        async Task Select(MirrorPeer peer,ushort actor)
        {
            var profile=TownMirrorTests.Profile(actor);await hub.Server(peer,0,2,profile);
            Check(peer.Actor==0,"Ordinary-channel profile must not bind a raid-channel connection");
            profile[4]=45;await hub.Server(peer,0,2,profile);
            await hub.Server(peer,0,23,TownMirrorTests.Placement(actor,57,1));await hub.Server(peer,0,24,TownMirrorTests.ActorList(actor,57,1));
        }
        async Task Invite(MirrorPeer source,MirrorPeer target,uint token)
        {
            Reset();var body=Invitation(target.Actor,token);
            await hub.Request(source,10,body);Check(rows[source.Id].Last() is {Ack:true,Op:10,Body:[1]},"Raid invitation must succeed");
            Check(rows[target.Id] is [{Ack:false,Op:2} identity,{Ack:false,Op:7,Body.Length:13}]&&
                identity.Body.SequenceEqual(source.Profile!),"The raid notice must follow the applicant's own native public profile");
            int count=rows[target.Id].Count;await hub.Request(source,10,body);Check(rows[target.Id].Count==count,"Retransmit must not open a second popup");
        }
        Packet Roster(MirrorPeer peer)=>rows[peer.Id].Last(r=>!r.Ack&&r.Op==578&&Op(r)==3);
        void Reset(){foreach(var list in rows.Values)list.Clear();}
    }
    private static async Task VerifyOrdinary()
    {
        const uint leaderMid=100001,mateMid=100002;
        var hub=new TownMirror(["57/1"],_=>{},ordinaryRaidRecruitment:true);
        using var leaderLogin=Login(leaderMid);
        using var mateLogin=Login(mateMid);
        using var otherRoleLogin=Login(mateMid);
        using var pendingLogin=new LauncherLoginBinding(100003,new byte[32],(_,_)=>Task.FromResult<LauncherSession?>(null));
        var rows=new Dictionary<MirrorPeer,List<Packet>>();
        byte[] create=RaidClient100Wire.BuildCreate(new(2,"Ordinary",0,0,0,7));
        var leader=await Add(3,leaderMid,0,leaderLogin);
        var mate=await Add(5,mateMid,0,mateLogin,selected:false);
        var otherRole=await Add(6,mateMid,1,otherRoleLogin);
        var unverified=await Add(8,100003,0,pendingLogin);
        var mismatched=await Add(9,100004,0,leaderLogin);
        var reserved=await Add(7,1906110604,0,null);
        foreach(var denied in new[]{mate,unverified,mismatched,reserved})
            await Refused(denied,656,create,"Ordinary recruitment requires a confirmed native selection and a matching authenticated MID");
        await hub.Server(otherRole,0,23,TownMirrorTests.Placement(6,57,2));
        await hub.Server(otherRole,0,24,TownMirrorTests.ActorList(6,57,2));
        await Refused(otherRole,656,create,"A confirmed selection cannot recruit outside the matching raid scene");
        await Select(otherRole,6,1,selected:true);
        await Select(mate,5,0,selected:true);
        foreach(byte nativeMode in new byte[]{0,3})
            Check(!await hub.Request(leader,656,RaidClient100Wire.BuildCreate(new(2,"Native",1,0,nativeMode,7))),
                "Native solo and squad creation must remain with the native service");
        await hub.Request(leader,656,create);
        Success(leader,656);
        Check(new[]{unverified,mismatched,reserved}.All(peer=>!rows[peer].Any(packet=>packet.Op is 577 or 578)),
            "Unauthenticated or mismatched sessions must not receive the ordinary raid directory");

        await hub.Request(mate,10,Invitation(3,100));Success(mate,10);
        await hub.Request(otherRole,10,Invitation(3,101));Success(otherRole,10);
        await hub.Request(leader,11,Answer(5,0));Success(leader,11);
        var roster=rows[leader].Last(p=>!p.Ack&&p.Op==578&&Op(p)==3);
        Check(roster.Body[8]==2&&rows[mate].Any(p=>!p.Ack&&p.Op==578&&p.Body.SequenceEqual(roster.Body)),
            "Both ordinary authenticated members must receive the same roster");
        await Refused(leader,11,Answer(6,0),"The roster cannot accept a second character under the same MID");
        await Refused(otherRole,10,Invitation(3,102),"A MID already in the roster cannot apply again");
        await Refused(leader,658,[],"Recruitment does not install a native battle");

        foreach(var peer in rows.Keys)await hub.Remove(peer);
        Console.WriteLine(JsonSerializer.Serialize(new{ordinaryRaidRecruitmentPassed=true,matchingLauncherAndNativeMid=true,
            nativeSelectionRequired=true,reservedIdentityDoesNotBypassAuthentication=true,oneMemberPerMid=true,
            matchingRaidSceneRequired=true,sharedRoster=true,nativeSoloAndSquadPassthrough=true,battleStarted=false}));

        async Task<MirrorPeer> Add(ushort actor,uint mid,ushort slot,LauncherLoginBinding? binding,bool selected=true)
        {
            var packets=new List<Packet>();
            var peer=new MirrorPeer(Guid.NewGuid(),batch=>{packets.AddRange(batch.Select(r=>new Packet(false,r.Opcode,r.Body)));return Task.CompletedTask;})
            {
                Reply=(op,body)=>{packets.Add(new(true,op,body));return Task.CompletedTask;},
                NativeRoutingKey=mid,NativeChannelType=45,RaidChannel=new(1,45),RaidRecruitmentLogin=binding
            };
            rows.Add(peer,packets);
            await hub.Add(peer);
            await Select(peer,actor,slot,selected);
            return peer;
        }
        async Task Select(MirrorPeer peer,ushort actor,ushort slot,bool selected)
        {
            await hub.Request(peer,4,BitConverter.GetBytes(slot));
            await hub.Server(peer,1,4,[selected?(byte)1:(byte)0]);
            var profile=TownMirrorTests.Profile(actor);profile[4]=45;
            await hub.Server(peer,0,2,profile);
            await hub.Server(peer,0,23,TownMirrorTests.Placement(actor,57,1));
            await hub.Server(peer,0,24,TownMirrorTests.ActorList(actor,57,1));
        }
        async Task Refused(MirrorPeer peer,ushort opcode,byte[] body,string reason)
        {
            rows[peer].Clear();
            Check(await hub.Request(peer,opcode,body)&&rows[peer].Single() is {Ack:true,Body:[0,..]},reason);
        }
        void Success(MirrorPeer peer,ushort opcode) =>
            Check(rows[peer].Last() is {Ack:true,Body:[1,..]} packet&&packet.Op==opcode,"Ordinary raid command was refused");
    }
    private static LauncherLoginBinding Login(uint mid)
    {
        var binding=new LauncherLoginBinding(mid,new byte[32],(_,_)=>Task.FromResult<LauncherSession?>(null));
        byte[] id=System.Text.Encoding.ASCII.GetBytes(mid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var login=new byte[4+id.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(login,(uint)id.Length);id.CopyTo(login,4);
        binding.CheckClientIdentity(1,login);
        var ack=new byte[13];
        ack[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(5),mid);
        binding.CheckNativeLogin(ack);
        return binding;
    }
    internal static byte[] Invitation(ushort target,uint token)
    {
        var body=new byte[13];
        BinaryPrimitives.WriteUInt16LittleEndian(body,target);body[2]=10;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),token);
        return body;
    }
    private static uint Op(Packet p)=>BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4));
    private static byte Squad(byte[] body,ushort actor)
    {
        int at=9;for(int i=0;i<body[8];i++)
        {
            int name=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at+3));
            if(BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at))==actor)return body[at+9+name];
            at+=70+name;
        }
        throw new InvalidDataException("Expected raid member absent");
    }
    internal static byte[] Answer(ushort actor,uint token,bool decline=false)
    {
        var body=new byte[decline?9:7];BinaryPrimitives.WriteUInt16LittleEndian(body,actor);body[2]=10;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),token);if(decline)body[7]=0x85;return body;
    }
    private static void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);}
}
