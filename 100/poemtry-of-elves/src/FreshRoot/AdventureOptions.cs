using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Npgsql;
namespace FreshRoot;

// Only manual changes add fields to an existing adventure ledger.
internal sealed partial class AdventureLedger
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public byte[] Weekly {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public int[] SkillPoints {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public Dictionary<int,PartyPreset> Parties {get;set;}
    internal sealed record PartyPreset(string Name,int[] Members,int[] Regions);
    private static Encoding NameEncoding => Encoding.GetEncoding(54936);

    // Positive keys refer to account characters, negative keys to the existing hire roster.
    private HashSet<int> Members(IEnumerable<CharRow> roster) =>
        roster.Where(ConquestBook.CanList).Select(x=>x.Id)
            .Concat(Hires.Where(h=>h.Id is >0 and <=int.MaxValue && h.Grade<=3)
                .GroupBy(h=>h.Id).Where(g=>g.Count()==1).Select(g=>-(int)g.Key)).ToHashSet();

    internal bool SetAdventureOption(ushort op,byte[] body,IEnumerable<CharRow> roster)
    {
        if(op==1795)
        {
            if(body.Length is not (6 or 8))return false;
            int id=BitConverter.ToInt32(body);
            if(id==4 && body[4..].All(v=>v==0)){SkillPoints=new int[4];return true;}
            if(id is <0 or >=4 || body.Length!=8)return false;
            var next=SkillPoints?.ToArray()??new int[4];
            if(next.Length!=4)return false;
            next[id]=BitConverter.ToInt32(body,4);
            if(next.Any(n=>n<0 || n>Level) || next.Sum()>Level)return false;
            SkillPoints=next;
            return true;
        }
        if(body.Length<8)return false;
        int index=BitConverter.ToInt32(body);
        if(index is <0 or >10)return false;
        var group=Parties?.GetValueOrDefault(index)??new PartyPreset("",new int[4],new int[4]);
        if(op==1798)
        {
            if(body.Length!=73)return false;
            var used=new HashSet<int>();
            var valid=Members(roster);
            var keys=new int[4];
            var regions=new int[4];
            for(int i=0;i<4;i++)
            {
                int pos=25+12*i;
                int hire=BitConverter.ToInt32(body,pos), region=BitConverter.ToInt32(body,pos+4),
                    hero=BitConverter.ToInt32(body,pos+8);
                if(hire < -1 || hero < -1 || (hire>0 && hero>0))return false;
                if(hire<=0 && hero<=0)continue;
                if(hero>0 && region is not (0 or 1))return false;
                int key=hero>0 ? hero : -hire;
                if(!valid.Contains(key) || !used.Add(key))return false;
                keys[i]=key;regions[i]=hero>0 ? region : 0;
            }
            group=group with {Members=keys,Regions=regions};
        }
        else if(op==1799)
        {
            int size=BitConverter.ToInt32(body,4);
            if(index==0 || size is <1 or >20 || body.Length!=8+size)return false;
            string name=NameEncoding.GetString(body,8,size);
            if(string.IsNullOrWhiteSpace(name) || name.Length>9 || name.Any(char.IsControl) ||
               !NameEncoding.GetBytes(name).AsSpan().SequenceEqual(body.AsSpan(8)))return false;
            group=group with {Name=name};
        }
        else return false;
        (Parties??=new())[index]=group;
        return true;
    }

    internal byte[] SkillsPacket()
    {
        int[] values=SkillPoints??new int[4];
        if(values.Length!=4 || values.Any(v=>v<0 || v>Level) || values.Sum()>Level)values=new int[4];
        var data=new List<byte>(12);
        Wire.PutU32(data,(uint)(Level-values.Sum()));
        foreach(var value in values)Wire.PutU16(data,(ushort)value);
        return data.ToArray();
    }

    internal byte[] PartiesPacket(IEnumerable<CharRow> roster)
    {
        var packet=new byte[4+11*73];
        packet[0]=11;
        var valid=Members(roster);
        for(int i=0;i<=10;i++)
        {
            int p=4+73*i;
            packet[p]=(byte)i;
            if(Parties?.GetValueOrDefault(i) is not { Members.Length:4, Regions.Length:4 } row)continue;
            var name=NameEncoding.GetBytes(row.Name??"");
            if(name.Length<=20)name.CopyTo(packet,p+4);
            for(int j=0;j<4;j++)
            {
                int key=row.Members[j], pos=p+25+j*12;
                if(!valid.Contains(key))continue;
                if(key<0)BitConverter.GetBytes(-key).CopyTo(packet,pos);
                else
                {
                    BitConverter.GetBytes(row.Regions[j]).CopyTo(packet,pos+4);
                    BitConverter.GetBytes(key).CopyTo(packet,pos+8);
                }
            }
        }
        return packet;
    }
}

public sealed partial class GameServer
{
    private GameSession[] SixPeers(GameSession actor) => _online.Values
        .Where(p=>p!=actor && p.Account==actor.Account && p.Stream!=null && p.Phase=="Town" && CurrentPlayer(p)).ToArray();
    private async Task PublishOptionsAsync(Stream stream,GameSession s,AdventureLedger ledger,ushort op)
    {
        if(op is 1795 or 1800)
            await SendAsync(stream,s,0,1878,ledger.SkillsPacket(),"adventure-skills1878");
        if(op is 1798 or 1799 or 1800)
            await SendAsync(stream,s,0,1879,ledger.PartiesPacket(_store.ListCharacters(s.Account)),"adventure-presets1879");
    }
    private async Task NotifyOptionsPeerAsync(GameSession peer,AdventureLedger ledger,ushort op)
    {
        try { await PublishOptionsAsync(peer.Stream,peer,ledger,op); }
        catch(Exception e) when(e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
        { _log.Write("adventure options peer disconnected"); }
    }
    private async Task HandleWeeklyDungeonsAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        byte[] data=null;
        try
        {
            if(CurrentPlayer(s) && s.Phase=="Town" && !IsDuelChannel(s) && !EpicReplay(s,op,s.EpicSequence))
                data=op switch
                {
                    781 when body.Length==1 && body[0]<=1 => _store.WeeklyCharacters(s.Selected,body[0]),
                    782 => _store.WeeklyCounts(s.Selected,body),
                    783 when body.Length==5 => _store.WeeklyDungeons(s.Selected,body),
                    _=>null
                };
        }
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or NpgsqlException)
        { _log.Write("weekly roster unavailable "+e.GetType().Name); }
        if(data==null)
        {
            byte[] failure=op==782 ? [..Packets.Fail(1),body.Length>0?body[0]:(byte)0,body.Length>1?body[1]:(byte)28,0] : Packets.Fail(3);
            await SendAsync(stream,s,1,op,failure,"adventure-weekly-denied");
            return;
        }
        if(op==783)RememberEpic(s,op,s.EpicSequence);
        if(op==782)await SendAsync(stream,s,1,op,[1],"adventure-weekly782");
        ushort notice=op==781?(ushort)705:op==782?(ushort)706:(ushort)708;
        await SendAsync(stream,s,0,notice,data,"adventure-weekly"+notice);
        if(op==783)
            foreach(var peer in SixPeers(s))await SendToSessionAsync(peer,0,708,data,"adventure-weekly-peer708");
    }
}
