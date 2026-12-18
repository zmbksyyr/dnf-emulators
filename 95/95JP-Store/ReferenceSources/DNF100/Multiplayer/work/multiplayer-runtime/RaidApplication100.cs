using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace Dnf100.Multiplayer;

// The CN recruitment window has a dedicated applicant list. Its C11 decision
// has the same actor and mode as direct invitations, but 0/1 means accept/refuse.
internal static class RaidApplication100
{
    internal const ushort Apply=814,Notice=745;
    internal const int ProfileLength=78,RemovalOffset=51;

    internal static (uint[] Keys,bool Withdraw) ReadRequest(ReadOnlySpan<byte> body)
    {
        if(body.IsEmpty||body[0] is <1 or >20)throw new InvalidDataException("Invalid raid target count");
        // Each target has five bytes. CN100 appends one u32, a u16 and
        // a mode byte. Mode 1 is sent when the client clears pending rows.
        int length=8+5*body[0];
        if(body.Length<length||body.Length>(length+7)/8*8||body[length-1]>1||body[length..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Invalid raid application length");
        var keys=new uint[body[0]];
        for(int i=0;i<keys.Length;i++)
        {
            var row=body[(1+5*i)..];
            ushort serial=BinaryPrimitives.ReadUInt16LittleEndian(row[1..]);
            if(serial is 0 or ushort.MaxValue||row[0]==0||row[3]==0)throw new InvalidDataException("Invalid raid identity");
            keys[i]=((uint)row[3]<<24)|((uint)row[0]<<16)|serial;
        }
        if(keys.Distinct().Count()!=keys.Length)throw new InvalidDataException("Duplicate target");
        return (keys,body[length-1]==1);
    }

    internal static byte[] Request(uint key)
    {
        var body=new byte[13];body[0]=1;body[1]=(byte)(key>>16);body[4]=body[5]=(byte)(key>>24);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),(ushort)key);
        return body;
    }

    internal static byte[] Profile(MirrorPeer peer)
    {
        var source=peer.Profile!;
        int nameLength=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(147)));
        if(nameLength is <1 or >30||source.Length<154+nameLength)throw new InvalidDataException("Invalid selected applicant identity");
        // CN100 reads a fixed 78-byte profile. Its level, job and name follow
        // the 95 layout, but its status tail extends beyond the 95 record.
        var body=new byte[ProfileLength];
        BinaryPrimitives.WriteUInt16LittleEndian(body,peer.Actor);
        body[4]=peer.RaidChannel!.Channel;body[5]=peer.RaidChannel.Group;
        if(peer.TradeInventory.Rows.FirstOrDefault(row=>row.Key==1).Value is {Length:>=10} coin&&BinaryPrimitives.ReadInt32LittleEndian(coin.AsSpan(2))==1)
            coin.AsSpan(6,4).CopyTo(body.AsSpan(6));
        int tail=151+nameLength;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(16),source[tail+2]);
        body[18]=source[tail];body[19]=source[tail+1];
        var encoding=Encoding.GetEncoding(936);
        string name=encoding.GetString(source,151,nameLength);
        encoding.GetEncoder().Convert(name.AsSpan(),body.AsSpan(20,29),true,out _,out _,out _);
        return body;
    }
}

internal sealed partial class TownMirror
{
    private async Task ApplyToRaidList(MirrorPeer peer,byte[] body)
    {
        uint[] keys;bool withdraw;
        try{(keys,withdraw)=RaidApplication100.ReadRequest(body);}
        catch(InvalidDataException){await RaidFailure(peer,RaidApplication100.Apply);return;}
        if(withdraw)
        {
            foreach(var pending in raidInvites.Where(i=>i.Value.Source==peer&&i.Value.ApplicationRow is not null&&
                keys.Contains(i.Value.Lobby.Key)).Select(i=>i.Key).ToArray())
                await RetireRaidInvite(pending);
            await peer.Reply!(RaidApplication100.Apply,[1]);return;
        }
        if(!RaidEligible(peer)||RaidOf(peer) is not null){await RaidFailure(peer,RaidApplication100.Apply);return;}
        await RemoveExpiredRaidInvites();
        var groups=new List<RaidLobby>();
        foreach(uint key in keys)
        {
            if(!raidLobbies.TryGetValue(key,out var lobby)||lobby.Leader.RaidChannel!=peer.RaidChannel||
               !RaidEligible(lobby.Leader)||!RaidHasRoom(lobby,peer))
            {await RaidFailure(peer,RaidApplication100.Apply);return;}
            groups.Add(lobby);
        }
        if(raidInvites.Values.Count(i=>i.Source==peer)+groups.Count(g=>!raidInvites.ContainsKey((peer.Id,g.Leader.Id)))>20)
        {await RaidFailure(peer,RaidApplication100.Apply);return;}
        if(groups.Any(g=>raidInvites.TryGetValue((peer.Id,g.Leader.Id),out var previous)&&
            (previous.Lobby!=g||previous.ApplicationRow is null)))
        {await RaidFailure(peer,RaidApplication100.Apply);return;}
        byte[] profile=RaidApplication100.Profile(peer);
        foreach(var lobby in groups)
        {
            var pair=(peer.Id,lobby.Leader.Id);
            // Retrying a request must preserve its original decision window.
            if(raidInvites.ContainsKey(pair))continue;
            raidInvites.Add(pair,new(peer,lobby.Leader,lobby,lobby.Leader,0,Stopwatch.GetTimestamp(),profile));
            // The 95 recruitment directory installs the public actor before its applicant row.
            if(!await Send(lobby.Leader,[(2,peer.Profile!),(RaidApplication100.Notice,profile)]))
            {
                raidInvites.Remove(pair);
                continue;
            }
            diagnostic(new{kind="raid-applicant-listed",source=peer.Actor,target=lobby.Leader.Actor,key=lobby.Key});
        }
        bool delivered=groups.Any(lobby=>raidInvites.ContainsKey((peer.Id,lobby.Leader.Id)));
        if(delivered)await peer.Reply!(RaidApplication100.Apply,[1]);else await RaidFailure(peer,RaidApplication100.Apply);
    }

    private async Task RemoveExpiredRaidInvites()
    {
        foreach(var key in raidInvites.Where(r=>Stopwatch.GetElapsedTime(r.Value.Created)>TimeSpan.FromSeconds(30)||
            !RaidEligible(r.Value.Source)||!RaidEligible(r.Value.Target)).Select(r=>r.Key).ToArray())await RetireRaidInvite(key);
    }

    private async Task RetireRaidInvite((Guid Source,Guid Target) pair)
    {
        if(!raidInvites.Remove(pair,out var invitation)||invitation.ApplicationRow is null||!Current(invitation.Target))return;
        byte[] removal=(byte[])invitation.ApplicationRow.Clone();removal[RaidApplication100.RemovalOffset]=1;
        await Send(invitation.Target,[(RaidApplication100.Notice,removal)]);
    }
}
