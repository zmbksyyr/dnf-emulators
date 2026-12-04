using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// The 100-version NOTI29 schema, checked against the supplied builder and the
// native-client reader. Cipher padding is validated after the complete schema.
internal sealed class NativeDungeonRoom
{
    // The client uses FF for a shared room. A numbered slot selects one
    // actor and puts other clients through the remote-actor loading branch.
    internal const byte AllPartyMembers=byte.MaxValue;
    internal sealed record Actor(uint Definition,ushort NativeId,uint Code,byte Level,byte Type,int Offset,bool Attached,byte AttachmentIndex);
    private readonly byte[] body;
    internal byte X=>body[0];
    internal byte Y=>body[1];
    internal byte Variant=>body[2];
    internal uint Seed=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3));
    internal uint Map {get;}
    internal Actor[] Actors {get;}
    internal int LogicalLength {get;}
    internal int SlotOffset {get;}
    internal byte PartySlot=>body[SlotOffset];
    internal byte[] CopyLogical()=>body.AsSpan(0,LogicalLength).ToArray();
    internal NativeDungeonRoom WithSeed(uint seed)
    {
        var copy=CopyLogical();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(3),seed);
        return new(copy);
    }

    internal NativeDungeonRoom WithRaidBoss(ushort id,uint template,byte level)
    {
        const int actorSize=22;
        if(Actors.Length>=byte.MaxValue||id is 0 or ushort.MaxValue||Actors.Any(actor=>actor.NativeId==id)||template==0||level==0)
            throw new InvalidDataException("Invalid raid boss projection");
        int end=19+Actors.Length*actorSize;
        var copy=new byte[LogicalLength+actorSize];
        body.AsSpan(0,end).CopyTo(copy);
        body.AsSpan(end,LogicalLength-end).CopyTo(copy.AsSpan(end+actorSize));
        copy[18]=checked((byte)(Actors.Length+1));
        var actor=copy.AsSpan(end,actorSize);
        BinaryPrimitives.WriteUInt32LittleEndian(actor[2..],Raids.NativeRaidBossSelection100.Definition);
        BinaryPrimitives.WriteUInt16LittleEndian(actor[6..],id);
        BinaryPrimitives.WriteUInt32LittleEndian(actor[8..],template);
        actor[12]=level;
        actor[13]=Raids.NativeRaidBossSelection100.Type;
        // Native 2.2 type-3 random boss rows use team 100 and zero
        // attachment fields in both guide routes captured in r134.
        BinaryPrimitives.WriteUInt32LittleEndian(actor[17..],100);
        return new(copy);
    }
    internal uint[] PrivateObjectKeys {get;}
    private readonly int tailOffset;

    internal NativeDungeonRoom(byte[] padded)
    {
        if(padded.Length<19||padded[13]!=1)throw new InvalidDataException("A complete native start-room projection is required");
        body=padded.ToArray();Map=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(14));
        if(Map==0||Map>int.MaxValue)throw new InvalidDataException("Native map identity differs");
        int at=19;Actors=new Actor[body[18]];
        for(int i=0;i<Actors.Length;i++){
            Require(22);ushort id=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at+6));
            if(id is 0 or ushort.MaxValue)throw new InvalidDataException("Native room actor identity differs");
            Actors[i]=new(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+2)),id,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)),body[at+12],body[at+13],at,body[at+15]!=0,body[at+16]);at+=22;
        }
        if(Actors.Select(a=>a.NativeId).Distinct().Count()!=Actors.Length)throw new InvalidDataException("Duplicate native actor identity");
        Require(1);int objects=body[at++];PrivateObjectKeys=new uint[objects];
        for(int i=0;i<objects;i++){Require(21);PrivateObjectKeys[i]=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+1));at+=21;}
        tailOffset=at;Require(2);at++;int groups=body[at++];
        for(int i=0;i<groups;i++){Require(1);int count=body[at++];Require(checked(count*20));at+=count*20;}
        Require(1);SlotOffset=at++;LogicalLength=at;
        if(body.Length-at>=16||body.AsSpan(at).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native room padding differs");
        void Require(int size){if(size<0||at>body.Length-size)throw new InvalidDataException("Truncated native room projection");}
    }

    internal bool SameWorld(NativeDungeonRoom other)
    {
        if((X,Y,Variant,Map)!=(other.X,other.Y,other.Variant,other.Map)||Actors.Length!=other.Actors.Length)return false;
        if(!body.AsSpan(7,7).SequenceEqual(other.body.AsSpan(7,7))||!body.AsSpan(tailOffset,SlotOffset-tailOffset).SequenceEqual(other.body.AsSpan(other.tailOffset,other.SlotOffset-other.tailOffset)))return false;
        for(int i=0;i<Actors.Length;i++){
            var a=Actors[i];var b=other.Actors[i];
            if((a.Definition,a.Code,a.Level,a.Type)!=(b.Definition,b.Code,b.Level,b.Type))return false;
            // Attachment, team and exclusion flags also belong to the world.
            if(!body.AsSpan(a.Offset,6).SequenceEqual(other.body.AsSpan(b.Offset,6))||!body.AsSpan(a.Offset+8,14).SequenceEqual(other.body.AsSpan(b.Offset+8,14)))return false;
        }
        return true;
    }

    internal byte[] Project(uint commonSeed,byte partySlot,IReadOnlyDictionary<ushort,ushort> nativeToWorld)
    {
        if(partySlot is >3 and not AllPartyMembers||Actors.Any(a=>!nativeToWorld.TryGetValue(a.NativeId,out var world)||world is 0 or ushort.MaxValue)||nativeToWorld.Values.Distinct().Count()!=nativeToWorld.Count)throw new InvalidDataException("Incomplete shared actor projection");
        var result=body.AsSpan(0,LogicalLength).ToArray();BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(3),commonSeed);result[SlotOffset]=partySlot;
        foreach(var actor in Actors)BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(actor.Offset+6),nativeToWorld[actor.NativeId]);
        return result;
    }

    // A client that entered another dungeon no longer has this scene cached.
    // Keep the full map and object tables, publishing the surviving actor rows.
    internal byte[] ProjectRemaining(uint seed,byte slot,IReadOnlyDictionary<ushort,ushort> nativeToWorld,
        IReadOnlySet<ushort> defeated)
    {
        byte[] full=Project(seed,slot,nativeToWorld);
        if(defeated.Count==0)return full;
        const int start=19,rowSize=22;
        int write=start;
        foreach(var actor in Actors)
        {
            if(defeated.Contains(nativeToWorld[actor.NativeId]))continue;
            full.AsSpan(actor.Offset,rowSize).CopyTo(full.AsSpan(write));
            write+=rowSize;
        }
        int tail=start+Actors.Length*rowSize;
        full.AsSpan(tail).CopyTo(full.AsSpan(write));
        full[18]=checked((byte)((write-start)/rowSize));
        return full[..(write+full.Length-tail)];
    }
}
