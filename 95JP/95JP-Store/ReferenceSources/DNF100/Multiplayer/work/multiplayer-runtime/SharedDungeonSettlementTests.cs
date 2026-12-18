using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedDungeonSettlementTests
{
    internal static async Task Run()
    {
        CheckPartyResultRows();
        using var fixture=JsonDocument.Parse(typeof(SharedDungeonSettlementTests).Assembly.GetManifestResourceStream("Dnf100.NativeSettlementFixture")!);
        var all=fixture.RootElement.GetProperty("members").EnumerateArray().ToArray();var output=new List<(ushort Actor,byte Class,ushort Op,byte[] Body)>();var commands=new List<(ushort Actor,ushort Op,byte[] Body)>();
        var peers=new MirrorPeer[2];var routes=new Dictionary<ushort,ushort>[2];
        for(int i=0;i<2;i++){ushort actor=all[i].GetProperty("actor").GetUInt16();var peer=new MirrorPeer(Guid.NewGuid(),rows=>{foreach(var row in rows)output.Add((actor,0,row.Opcode,row.Body));return Task.CompletedTask;}){Actor=actor};peer.Reply=(op,body)=>{output.Add((actor,1,op,body));return Task.CompletedTask;};peer.NativeCommand=(op,body)=>{commands.Add((actor,op,body));return Task.CompletedTask;};peers[i]=peer;routes[i]=[];ushort next=32768;foreach(var room in all[i].GetProperty("rooms").EnumerateArray().Select(r=>new NativeDungeonRoom(Convert.FromHexString(r.GetString()!))))foreach(var monster in room.Actors)routes[i].Add(monster.NativeId,next++);}
        var owner=new SharedDungeonSettlement(peers.Select((p,i)=>(p,(byte)i,(IReadOnlyDictionary<ushort,ushort>)routes[i])).ToArray(),_=>{});
        void Check(bool value,string message){if(!value)throw new Exception(message);}
        byte[] Frame(int member,ushort op,int occurrence=0)=>Convert.FromHexString(all[member].GetProperty("frames").EnumerateArray().Where(f=>f.GetProperty("opcode").GetUInt16()==op).ElementAt(occurrence).GetProperty("bodyHex").GetString()!);
        var extension=Frame(0,35);int tail=159+checked((int)BinaryPrimitives.ReadUInt32LittleEndian(extension.AsSpan(155)))*8;
        for(int i=0;i<8;i++)tail+=1+8*extension[tail];
        foreach(uint originalTotal in new uint[]{180,371})
        {
            BinaryPrimitives.WriteUInt32LittleEndian(extension.AsSpan(tail+30),originalTotal);
            var native22=NativeSettlementProjection.Rewards(extension,routes[0]);
            var rebuilt=NativeSettlementProjection.Rewards(native22,[(0,native22)]);
            Check(BinaryPrimitives.ReadUInt32LittleEndian(native22.Tail.AsSpan(30))==originalTotal&&
                  BinaryPrimitives.ReadUInt32LittleEndian(rebuilt.AsSpan(rebuilt.Length-60))==originalTotal,
                  "2.2 recipient reward extension was not preserved");
        }
        extension[tail+34]=1;
        try{_ = NativeSettlementProjection.Rewards(extension,routes[0]);throw new Exception("Unknown native settlement reward field accepted");}
        catch(InvalidDataException){}
        var foreign=NativeSettlementProjection.DiagnosticResult(5);await owner.Request(peers[0],46,foreign);var corrupt=NativeSettlementProjection.DiagnosticResult(3);corrupt[49]^=1;await owner.Request(peers[0],46,corrupt);Check(commands.Count==0&&output.Count==2&&output.All(p=>p.Body[0]==0),"Invalid result attribution or checksum reached native assets");output.Clear();
        for(int i=0;i<2;i++){await owner.Request(peers[i],46,NativeSettlementProjection.DiagnosticResult(peers[i].Actor));await owner.Native(peers[i],0,34,Frame(i,34));await owner.Native(peers[i],0,35,Frame(i,35));if(i==0)Check(output.Count==0,"One member's result escaped the shared barrier");}
        foreach(var peer in peers){var score=output.Single(p=>p.Actor==peer.Actor&&p.Op==34).Body;Check(score[8]==2&&BinaryPrimitives.ReadUInt16LittleEndian(score.AsSpan(9))==3&&BinaryPrimitives.ReadUInt16LittleEndian(score.AsSpan(16))==5,"Shared score rows name different members");var reward=output.Single(p=>p.Actor==peer.Actor&&p.Op==35).Body;int named=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(155)));Check(named==27&&BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(159))==32768,"Native experience identities leaked into the shared result");int at=159+named*8;for(int slot=0;slot<8;slot++){int count=reward[at];Check(slot<2?count>0:count==0,"Free card rewards target the wrong member slot");at+=1+count*8;}}
        int nativeResults=commands.Count;await owner.Request(peers[0],46,NativeSettlementProjection.DiagnosticResult(3));Check(commands.Count==nativeResults,"Repeated displayed result was dispatched to native assets again");output.Clear();
        var changed=NativeSettlementProjection.DiagnosticResult(3);changed[1]=1;BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(49),NativeDeathReport.Fold(changed.AsSpan(0,49)));
        await owner.Request(peers[0],46,changed);Check(commands.Count==nativeResults&&output.Count==1&&output[0] is {Op:46,Body:[0,..]},"Changed frozen result was replayed as accepted");output.Clear();
        for(int i=0;i<2;i++){await owner.Request(peers[i],69,[]);await owner.Native(peers[i],1,69,Frame(i,69));await owner.Request(peers[i],70,[]);await owner.Native(peers[i],1,70,Frame(i,70));if(i==0)Check(!output.Any(p=>p.Op==70),"Card layout escaped before the second member prepared");}
        var layout=output.First(p=>p.Op==70).Body;Check(layout.Length==17&&Enumerable.Range(0,8).All(i=>BinaryPrimitives.ReadUInt16LittleEndian(layout.AsSpan(1+2*i))==(i is 0 or 1 or 4 or 5?(ushort)1:ushort.MaxValue)),"Common free/paid card eligibility differs");output.Clear();
        int beforeForeign=commands.Count;await owner.Request(peers[1],71,new byte[8]);Check(commands.Count==beforeForeign&&output.Single().Body[0]==0,"Another member's card selection reached native assets");output.Clear();
        for(int side=0;side<2;side++)for(int i=0;i<2;i++){
            var request=new byte[8];request[0]=(byte)side;request[1]=(byte)i;await owner.Request(peers[i],71,request);Check(commands.Last().Body[1]==0,"Private card participant was not mapped to the native solo carrier");await owner.Native(peers[i],1,71,Frame(i,71,side==0?0:2));
        }
        foreach(var peer in peers){var final=output.Last(p=>p.Actor==peer.Actor&&p.Op==71).Body;int at=1;for(byte slot=0;slot<8;slot++){Check(final[at]==(slot<2?slot:(byte)255)&&final[at+1]==(slot<2?slot:(byte)255),"Free/paid result owners were not projected to stable party slots");at+=4+final[at+2]*8;}Check(at==final.Length,"Variable paid card rewards were truncated or extended");}
        Check(!owner.Pending,"Completed native settlement retained a pending effect");
        output.Clear();
        var interrupted=new SharedDungeonSettlement(peers.Select((p,i)=>(p,(byte)i,(IReadOnlyDictionary<ushort,ushort>)routes[i])).ToArray(),_=>{});
        foreach(var peer in peers)await interrupted.Request(peer,46,NativeSettlementProjection.DiagnosticResult(peer.Actor));
        await interrupted.Native(peers[0],0,34,Frame(0,34));
        await interrupted.RemoveMember(peers[1]);
        Check(interrupted.Pending,"Survivor's native rewards were considered complete before the receipt");
        await interrupted.Native(peers[0],0,35,Frame(0,35));
        Check(!interrupted.Pending&&output.Count==2&&output.Single(p=>p.Op==34).Body[8]==1,"Interrupted result did not publish the surviving roster");
        Console.WriteLine(JsonSerializer.Serialize(new{sharedDungeonSettlementPassed=true,actualNativeFreePaidFixtures=true,partyResultSizes=new[]{2,3,4},completeResultRosterChecked=true,ownResultStatisticsPreserved=true,changedFrozenResultRejected=true,foreignResultAndChecksumRejected=true,sharedResultBarrier=true,experienceActorIdsMapped=true,freeRewardSlotsCombined=true,privatePaidPricesPreserved=true,cardLayoutBarrier=true,privateCardParticipantMapped=true,freePaidOwnerSlotsMapped=true,variablePaidRowsPreserved=true,repeatedResultDoesNotRecommit=true,disconnectDrainsOwnResultWithoutPartialRoster=true,nativeExePlayVerified=false,publicEnabled=false}));
    }

    private static void CheckPartyResultRows()
    {
        ushort[] all=[3,5,6,7];
        foreach(int count in new[]{2,3,4})
        {
            var roster=all.Take(count).ToHashSet();int maximumAt=4+count*7,checksumAt=maximumAt+38;
            var source=new byte[(checksumAt+4+15)/16*16];source[1]=73;source[3]=(byte)count;
            // 成员行顺序可以不同，不能把发送者误当作第一个成员。
            for(int i=0;i<count;i++)
            {
                int at=4+i*7;BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(at),all[count-i-1]);
                BinaryPrimitives.WriteUInt32LittleEndian(source.AsSpan(at+2),(uint)(1200+i));source[at+6]=(byte)(10+i);
            }
            source[maximumAt]=(byte)(9+count);for(int i=0;i<37;i++)source[maximumAt+1+i]=(byte)(i+1);
            Seal(source);
            foreach(ushort actor in roster)
            {
                int own=4+7*Array.IndexOf(all.Take(count).Reverse().ToArray(),actor);
                var native=NativeSettlementProjection.PlayResult(source,actor,roster);
                if(native.Length!=64||native[1]!=73||native[3]!=1||!native.AsSpan(4,7).SequenceEqual(source.AsSpan(own,7))||
                    native[11]!=source[own+6]||!native.AsSpan(12,37).SequenceEqual(source.AsSpan(maximumAt+1,37))||
                    BinaryPrimitives.ReadUInt32LittleEndian(native.AsSpan(49))!=NativeDeathReport.Fold(native.AsSpan(0,49)))
                    throw new Exception("Full party result changed the sender statistics, tail or native checksum");
            }
            Reject(source,999,roster);
            Reject(source,3,new HashSet<ushort>{3,5,999});
            var duplicate=source.ToArray();duplicate.AsSpan(4,2).CopyTo(duplicate.AsSpan(11));Seal(duplicate);Reject(duplicate,3,roster);
            var wrongMaximum=source.ToArray();wrongMaximum[maximumAt]++;Seal(wrongMaximum);Reject(wrongMaximum,3,roster);
            var corrupt=source.ToArray();corrupt[checksumAt]^=1;Reject(corrupt,3,roster);
            var padding=source.ToArray();padding[^1]=1;Reject(padding,3,roster);
            void Seal(byte[] body)=>BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(checksumAt),NativeDeathReport.Fold(body.AsSpan(0,checksumAt)));
        }
        static void Reject(byte[] body,ushort actor,IReadOnlySet<ushort> roster)
        {
            try{NativeSettlementProjection.PlayResult(body,actor,roster);}catch(InvalidDataException){return;}
            throw new Exception("Invalid party result reached the native projection");
        }
    }
}
