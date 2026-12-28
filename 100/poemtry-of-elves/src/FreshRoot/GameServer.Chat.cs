using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private Task RejectChatAsync(Stream stream, GameSession s, ushort error) =>
        SendAsync(stream,s,1,17,GuildClientPackets.Rejected(error),"chat-denied17");

    private bool ChatReady(GameSession p) => CurrentPlayer(p) && !p.TakenOver && p.Stream!=null &&
        p.Phase is "Town" or "DungeonSelect" or "Dungeon";

    private static void ChatString(List<byte> packet,string text)
    {
        var bytes=GuildChatEncoding.GetBytes(text);
        Wire.PutU32(packet,(uint)bytes.Length);
        packet.AddRange(bytes);
    }

    private async Task RouteTextChatAsync(Stream stream,GameSession s,byte[] body,byte kind,string text,int offset)
    {
        if(!ChatReady(s) || s.Selected.Id is <=0 or >=65535)
        {
            await RejectChatAsync(stream,s,1);
            return;
        }
        if(kind is 1 or 38 or 43)
        {
            await DirectChatAsync(stream,s,body,kind,text,offset);
            return;
        }

        IEnumerable<GameSession> recipients;
        if(kind is 57 or 58)
        {
            if(s.Anton==null || (kind==58 && s.Anton.CharacterId!=s.Selected.Id))
            {
                await RejectChatAsync(stream,s,3);
                return;
            }
            recipients=RaidSessions(s);
        }
        else if(kind==3 && s.Phase=="Town")
            recipients=_online.Values.Where(p=>SharesTown(s,p));
        else if(kind is 2 or 3)
        {
            var members=_parties.Members(s.PartyId);
            bool joined=s.PartyId!=0 && members.Contains((s.Account,(uint)s.Selected.Id));
            if(kind==2 && !joined)
            {
                await RejectChatAsync(stream,s,1);
                return;
            }
            recipients=joined ? _online.Values.Where(p=>p.Selected!=null && p.PartyId==s.PartyId &&
                p.GamePort==s.GamePort && members.Contains((p.Account,(uint)p.Selected.Id)) &&
                (kind==2 || (p.Phase==s.Phase && p.DungeonId==s.DungeonId))) : Array.Empty<GameSession>();
        }
        else
        {
            await RejectChatAsync(stream,s,1);
            return;
        }

        var peers=recipients.Where(p=>p!=s && ChatReady(p) && !BlockedPair(s,p)).Distinct().ToArray();
        var packet=new List<byte>{kind};
        Wire.PutU16(packet,(ushort)s.Selected.Id);
        packet.Add(0);
        ChatString(packet,text);
        ChatString(packet,s.Selected.Name);
        byte[] notice=packet.ToArray();
        await SendAsync(stream,s,1,17,Packets.Ack(),"chat-ack17");
        await SendAsync(stream,s,0,12,notice,"chat-self12");
        foreach(var peer in peers)
            if(ChatReady(peer))await SendToSessionAsync(peer,0,12,notice,"chat-peer12");
        _log.Write($"DIAG chat17 kind={kind} char={s.Selected.Id} peers={peers.Length}");
    }

    private async Task DirectChatAsync(Stream stream,GameSession s,byte[] body,byte kind,string text,int offset)
    {
        if(body.Length-offset<6 || body.Length-offset>36 ||
           BitConverter.ToUInt32(body,offset)!=body.Length-offset-5)
        {
            await RejectChatAsync(stream,s,1);
            return;
        }
        string name;
        try { name=GuildChatEncoding.GetString(body,offset+4,body.Length-offset-5); }
        catch(DecoderFallbackException){await RejectChatAsync(stream,s,1);return;}
        ushort target=BitConverter.ToUInt16(body,1);
        var group=_table?.Endpoints.FirstOrDefault(e=>e.Port==s.GamePort)?.Def.Group ?? 0;
        if(group is 0 or >255 || (body[^1]!=0 && body[^1]!=group) || string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
        {
            await RejectChatAsync(stream,s,3);
            return;
        }
        var matches=_online.Values.Where(p=>p!=s && ChatReady(p) &&
            string.Equals(p.Selected.Name,name,StringComparison.OrdinalIgnoreCase) &&
            (target is 0 or ushort.MaxValue || target==p.Selected.Id) &&
            _table.Endpoints.Any(e=>e.Port==p.GamePort && e.Def.Group==group)).Take(2).ToArray();
        if(matches.Length!=1 || BlockedPair(s,matches[0]))
        {
            await RejectChatAsync(stream,s,3);
            return;
        }
        // Private messages have a local client echo. N65 goes only to the recipient.
        var packet=new List<byte>{kind==43?(byte)1:kind,0};
        ChatString(packet,s.Selected.Name);
        packet.Add((byte)group);
        ChatString(packet,text);
        ChatString(packet,"");
        if(kind==38)ChatString(packet,s.Selected.Name);
        try { await SendAsync(matches[0].Stream,matches[0],0,65,packet.ToArray(),"whisper65"); }
        catch(Exception ex) when(ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            await RejectChatAsync(stream,s,3);
            return;
        }
        await SendAsync(stream,s,1,17,Packets.Ack(),"whisper-ack17");
    }
}
