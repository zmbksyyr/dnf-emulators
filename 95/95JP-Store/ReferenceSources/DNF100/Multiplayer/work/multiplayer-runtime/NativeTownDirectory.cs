using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace Dnf100.Multiplayer;

internal sealed class NativeTownDirectory
{
    internal sealed record Entry(uint Mid,byte Group,byte Channel,byte[] Name,byte Level,byte Job,byte Growth,
        MirrorPeer Peer,TownMirror Mirror,ushort Actor,ulong Generation);
    private readonly ConcurrentDictionary<Guid,Entry> online=[];

    internal byte[]? Publish(MirrorPeer peer,TownMirror mirror)
    {
        if(peer.SocialLogin is not {Established:true} login||peer.Profile is not {} profile)return null;
        int nameLength=BinaryPrimitives.ReadInt32LittleEndian(profile.AsSpan(147));
        int tail=151+nameLength;
        var name=profile.AsSpan(151,nameLength).ToArray();
        var previous=online.GetValueOrDefault(peer.Id);
        online[peer.Id]=new(login.Mid,profile[3],profile[4],name,profile[tail+2],profile[tail],profile[tail+1],
            peer,mirror,peer.Actor,peer.SelectionGeneration);
        return previous is null||previous.Group!=profile[3]||previous.Channel!=profile[4]||!previous.Name.SequenceEqual(name)?name:null;
    }

    internal byte[]? Remove(MirrorPeer peer)=>online.TryRemove(peer.Id,out var previous)?previous.Name:null;

    internal Entry? Find(uint mid)=>online.Values.Where(entry=>entry.Mid==mid).Take(2).ToArray() is [var only]?only:null;

    internal Entry? FindActor(ushort actor,byte group)=>online.Values
        .Where(entry=>entry.Actor==actor&&entry.Group==group).Take(2).ToArray() is [var only]?only:null;

    internal Entry? Selected(MirrorPeer peer)=>online.GetValueOrDefault(peer.Id);
    internal bool IsCurrent(Entry entry)=>Selected(entry.Peer) is {} selection&&
        selection.Actor==entry.Actor&&selection.Generation==entry.Generation&&selection.Mid==entry.Mid;

    internal Entry? Find(byte group,ReadOnlySpan<byte> name)
    {
        Entry? target=null;
        foreach(var entry in online.Values)
        {
            if(entry.Group!=group||!entry.Name.AsSpan().SequenceEqual(name))continue;
            if(target is not null)return null;
            target=entry;
        }
        return target;
    }

    internal (byte Group,byte Channel)? Locate(ReadOnlySpan<byte> name)
    {
        Entry? target=null;
        foreach(var entry in online.Values)
        {
            if(!entry.Name.AsSpan().SequenceEqual(name))continue;
            // Two simultaneous copies are ambiguous during a channel switch.
            if(target is not null)return null;
            target=entry;
        }
        return target is null?null:(target.Group,target.Channel);
    }

    internal byte[] Follow(ReadOnlySpan<byte> body)
    {
        // C798 (4cd7e74) writes a name selector followed by a DSTR. The
        // original ACK reader (4cb6580) also reads the server and channel.
        if(body.Length<6)return [0,2,0];
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
        if(length is <1 or >30||body.Length<5+length)return [0,2,0];
        int end=5+(int)length;
        if(body.Length-end>=16||body[end..].IndexOfAnyExcept((byte)0)>=0)return [0,2,0];
        if(Locate(body[5..end]) is not {} target)return [0,19,0];
        var reply=new byte[end+3];
        reply[0]=1;
        body[..end].CopyTo(reply.AsSpan(1));
        reply[^2]=target.Group;
        reply[^1]=target.Channel;
        return reply;
    }
}
