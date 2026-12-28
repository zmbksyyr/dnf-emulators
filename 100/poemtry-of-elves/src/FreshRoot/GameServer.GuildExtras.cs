using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Use durable local counters. Unknown categories remain zero.
    internal static int[] GuildScores(Guild g)
    {
        var members=g.Members.Values;
        return [Math.Min(100,members.Count),Math.Min(90,members.Count(m=>m.WeeklyContribution>0)),
            (int)Math.Clamp(members.Where(m=>m.ContributionMonth==g.ScoreMonth).Sum(m=>m.MonthlyContribution),0,1000),
            Math.Clamp(g.ScoreClears,0,120),0,0];
    }
    internal static void AdvanceScores(GuildBook book,DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int month=local.Year*100+local.Month;
        if(book.Guilds.All(g=>g.ScoreMonth==month))return;
        int prev=local.AddMonths(-1).Year*100+local.AddMonths(-1).Month;
        int rank=0;
        foreach(var g in book.Guilds.Where(g=>g.ScoreMonth!=month)
            .OrderByDescending(g=>GuildScores(g).Sum()).ThenBy(g=>g.Id))
        {
            g.OlderRank=g.ScoreMonth==prev?g.PreviousRank:0;
            g.PreviousRank=g.ScoreMonth==prev?++rank:0;
            g.PreviousScores=g.ScoreMonth==prev?GuildScores(g):new int[6];
            g.ScoreClears=0;g.ScoreMonth=month;
        }
    }
}

public sealed partial class GameServer
{
    internal static byte[] GuildTable(CharStore.GuildBook book,Guild? own,ushort op,byte[] body)
    {
        var entries=book.Guilds.Select(g=>(g,scores:CharStore.GuildScores(g)))
            .OrderByDescending(x=>x.scores.Sum()).ThenBy(x=>x.g.Id).ToArray();
        if(op==1498 && own!=null)
        {
            var data=new byte[117];data[0]=1;
            void Number(int pos,int value)=>BitConverter.TryWriteBytes(data.AsSpan(pos),value);
            void Float(int pos,int value)=>BitConverter.TryWriteBytes(data.AsSpan(pos),(float)value);
            int rank=Array.FindIndex(entries,x=>x.g.Id==own.Id);
            if(rank<0)return Packets.Fail(106);
            var scores=entries[rank].scores;
            var old=own.PreviousScores;
            Number(1,own.Id);Number(5,rank+1);Float(9,scores.Sum());
            Number(13,own.PreviousRank);Float(17,old.Sum());Number(21,own.OlderRank);
            for(int i=0;i<2;i++)
            {
                var row=i==0?scores:old;
                Float(29+i*24,row[0]);Float(33+i*24,row[1]);Float(37+i*24,row[3]);
                Float(77+i*20,row[4]);Float(81+i*20,row[5]);Float(93+i*20,row[2]);
            }
            return data;
        }
        if(op!=1499 || body.Length!=4 || body[0]>1 || body[1]>1)return Packets.Fail(20);
        int page=Math.Max(1,(int)BitConverter.ToUInt16(body,2));
        int start=body[0]==1?0:(page-1)*50;
        int count=Math.Clamp(entries.Length-start,0,body[0]==1?3:50);
        var list=new byte[6+80*count];list[0]=1;list[1]=body[0];
        BitConverter.TryWriteBytes(list.AsSpan(2),(ushort)page);
        BitConverter.TryWriteBytes(list.AsSpan(4),(ushort)count);
        for(int i=0;i<count;i++)
        {
            var (g,values)=entries[start+i];
            int at=6+80*i;
            BitConverter.TryWriteBytes(list.AsSpan(at),g.Id);
            BitConverter.TryWriteBytes(list.AsSpan(at+4),start+i+1);
            BitConverter.TryWriteBytes(list.AsSpan(at+8),(float)values.Sum());
            list[at+12]=1;
            Field(list,at+20,23,g.Name);Field(list,at+43,30,CharStore.MasterNameOf(g));
            BitConverter.TryWriteBytes(list.AsSpan(at+74),(ushort)g.Members.Count);
            list[at+76]=(byte)CharStore.GuildClassOf(g);
        }
        return list;
    }

    private static void Field(byte[] data,int at,int size,string value)
    {
        GuildChatEncoding.GetEncoder().Convert(value.AsSpan(),data.AsSpan(at,size),true,out _,out _,out _);
    }

    private static void WriteCircle(byte[] data,int at,Guild g,Guild.Circle c)
    {
        BitConverter.TryWriteBytes(data.AsSpan(at),c.Id);
        data[at+10]=(byte)Math.Min(255,g.EffectiveMemberCapacity);
        data[at+11]=(byte)(c.Access==""?0:1);
        Field(data,at+12,30,c.Name);Field(data,at+42,51,c.Description);
        Field(data,at+93,31,g.Members.GetValueOrDefault(c.Leader)?.Name??"");
        BitConverter.TryWriteBytes(data.AsSpan(at+124),c.Leader);
    }

    private async Task CircleListsAsync(GameSession peer,Guild guild)
    {
        byte[] groups=new byte[1320], members=new byte[12004];
        int n=0,i=0;
        foreach(var c in guild.Circles.Take(10))
        {
            WriteCircle(groups,132*i++,guild,c);
            foreach(int member in c.Users.Where(guild.Members.ContainsKey))
            {
                if(n>=1000)break;
                BitConverter.TryWriteBytes(members.AsSpan(4+12*n),c.Id);
                BitConverter.TryWriteBytes(members.AsSpan(8+12*n++),member);
            }
        }
        BitConverter.TryWriteBytes(members.AsSpan(),n);
        await SendToSessionAsync(peer,0,1912,groups,"circle-list");
        await SendToSessionAsync(peer,0,1914,members,"circle-members");
    }

    private async Task CircleChatAsync(Stream stream,GameSession s,string text)
    {
        var guild=_store.GuildMembership(s.Selected.Id);
        var circle=guild?.Circles.FirstOrDefault(c=>c.Users.Contains(s.Selected.Id));
        if(circle==null || GuildChatEncoding.GetByteCount(text)>255)
        {await RejectChatAsync(stream,s,1);return;}
        byte[] data=new byte[313];
        BitConverter.TryWriteBytes(data.AsSpan(4),(ushort)s.Selected.Id);
        Field(data,10,29,s.Selected.Name);Field(data,57,255,text);
        await SendAsync(stream,s,1,17,[1],"circle-chat");
        foreach(var peer in OnlineGuildSessions(guild!))
            if(circle.Users.Contains(peer.Selected.Id) && !BlockedPair(s,peer))
                await SendToSessionAsync(peer,0,1910,data,"circle-chat1910");
    }

    private async Task EnvelopeCountAsync(GameSession peer,Guild g,CharStore.GuildBook book,DateTimeOffset now)
    {
        if(peer.Selected is not {} row || !g.Members.ContainsKey(row.Id))return;
        int count=g.Envelopes.Count(e=>e.Available(row.AccountId,now.ToUnixTimeSeconds()));
        int taken=CharStore.TakenToday(book,row.AccountId,now);
        await SendToSessionAsync(peer,0,1256,[..BitConverter.GetBytes(count),..BitConverter.GetBytes(taken)],"envelopes1256");
    }

    private static byte[] EnvelopeList(Guild guild,CharStore.GuildBook book,CharRow row,DateTimeOffset now)
    {
        long unix=now.ToUnixTimeSeconds();
        var gifts=guild.Envelopes.Where(e=>e.Until+86400>unix).OrderByDescending(e=>e.Id).Take(500).ToArray();
        byte[] data=new byte[15+44*gifts.Length];data[0]=1;
        // 30 is the V34 minimum for enabling the purchase button on this page.
        BitConverter.TryWriteBytes(data.AsSpan(1),(ushort)Math.Max(30,guild.Members.Count));
        BitConverter.TryWriteBytes(data.AsSpan(3),CharStore.EnvelopeSpent(row,now));
        BitConverter.TryWriteBytes(data.AsSpan(7),CharStore.TakenToday(book,row.AccountId,now));
        BitConverter.TryWriteBytes(data.AsSpan(11),gifts.Length);
        for(int i=0;i<gifts.Length;i++)
        {
            var e=gifts[i];int at=15+44*i;
            BitConverter.TryWriteBytes(data.AsSpan(at),e.Id);
            BitConverter.TryWriteBytes(data.AsSpan(at+4),e.Item);
            Field(data,at+8,30,e.Sender);
            data[at+38]=(byte)(e.Shares-e.Claims.Count);
            data[at+39]=(byte)(e.Available(row.AccountId,unix)?0:1);
            BitConverter.TryWriteBytes(data.AsSpan(at+40),(uint)e.Until);
        }
        return data;
    }

    private async Task GuildExtrasAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        Task Reply(byte[] data)=>SendAsync(stream,s,1,op,data,"guild-extra"+op);
        uint action=op==1774 && body.Length==118?BitConverter.ToUInt32(body,114):0;
        byte[] Result(uint error)=>[1,..BitConverter.GetBytes(action),..BitConverter.GetBytes(error)];
        var now=DateTimeOffset.UtcNow;
        try
        {
            if(!CurrentPlayer(s) || s.Phase!="Town" || IsDuelChannel(s))throw new GuildOpException("请在城镇操作");
            var row=s.Selected;
            var book=_store.ReadGuildBook();
            var g=book.Guilds.SingleOrDefault(x=>x.Members.ContainsKey(row.Id));
            if(op is 1498 or 1499)
            {
                CharStore.AdvanceScores(book,now);
                await Reply(GuildTable(book,g,op,body));return;
            }
            if(g==null)throw new GuildOpException("尚未加入公会");
            int id=body.Length>=17?BitConverter.ToInt32(body,13):0;
            if(op==1775)
            {
                var c=g.Circles.FirstOrDefault(x=>x.Id==id);
                byte[] info=new byte[96];info[0]=1;
                if(c==null)info[1]=1;
                else
                {
                    BitConverter.TryWriteBytes(info.AsSpan(5),id);
                    info[9]=(byte)(c.Access==""?0:1);Field(info,10,30,c.Name);Field(info,40,51,c.Description);
                    BitConverter.TryWriteBytes(info.AsSpan(91),c.Leader);
                }
                await Reply(info);return;
            }
            if(op==1774)
            {
                if(action==11)
                {
                    await Reply(Result(0));
                    await SendGuildInfoAsync(stream,s,g,g.GradeOf(row.Id),"circle-refresh",false);
                    await CircleListsAsync(s,g);return;
                }
                if(body.Length!=118 || EpicReplay(s,op,s.EpicSequence))throw new GuildOpException("无效的小组操作");
                string Fixed(int at,int len)=>GuildChatEncoding.GetString(body,at,len).TrimEnd('\0').Trim();
                string password=Fixed(104,5);
                int target=BitConverter.ToInt32(body,109);
                bool secret=action==1 && password==""?body[18]==1:body[18]!=0;
                var (updated,c)=_store.EditCircle(row,action,id,target,Fixed(23,30),Fixed(53,51),secret,password);
                RememberEpic(s,op,s.EpicSequence);
                await Reply(Result(0));
                bool removed=!updated.Circles.Contains(c);
                foreach(var peer in OnlineGuildSessions(updated))
                {
                    if(action<=6 || removed)
                    {
                        var note=new byte[136];
                        BitConverter.TryWriteBytes(note.AsSpan(),removed?2u:action);
                        WriteCircle(note,4,updated,c);
                        await SendToSessionAsync(peer,0,1908,note,"circle-change");
                    }
                    if(!removed && action is 1 or 7 or 8 or 9 or 10)
                    {
                        int who=action is 9 or 10?target:row.Id;
                        var note=new byte[45];
                        BitConverter.TryWriteBytes(note.AsSpan(),c.Id);
                        BitConverter.TryWriteBytes(note.AsSpan(6),who);
                        BitConverter.TryWriteBytes(note.AsSpan(11),action==1?7u:action);
                        Field(note,15,30,updated.Members[who].Name);
                        await SendToSessionAsync(peer,0,1909,note,"circle-user");
                    }
                    await CircleListsAsync(peer,updated);
                }
                return;
            }
            if(op==1294){await Reply(EnvelopeList(g,book,row,now));return;}
            if(op==1296 && body.Length==17)
            {
                var gift=g.Envelopes.FirstOrDefault(e=>e.Id==id && e.Until+86400>now.ToUnixTimeSeconds());
                if(gift==null)throw new GuildOpException("红包已失效");
                byte[] data=new byte[5+36*gift.Claims.Count];data[0]=1;data[1]=(byte)gift.Claims.Count;
                for(int i=0;i<gift.Claims.Count;i++)
                {
                    var claim=gift.Claims[i];int at=5+36*i;
                    data[at]=(byte)(i+1);Field(data,at+1,30,claim.Name);
                    BitConverter.TryWriteBytes(data.AsSpan(at+31),claim.Amount);
                }
                await Reply(data);return;
            }
            if(op==1297 && body.Length==18 && !EpicReplay(s,op,s.EpicSequence))
            {
                var sent=_store.SendEnvelope(row,id,body[17],now);
                RememberEpic(s,op,s.EpicSequence);
                ApplyTicketRow(s,sent.Row);
                await SendGuildBagAsync(stream,s,"envelope");
                await Reply([1,0,0,0,0,..BitConverter.GetBytes(id),..BitConverter.GetBytes(sent.Value)]);
            }
            else if(op==1298 && body.Length==17)
            {
                int amount=_store.TakeEnvelope(row,id,now);
                await SendAsync(stream,s,0,53,Wallet53(s,_store.GetCera(row)),"envelope-wallet");
                await Reply([1,0,0,0,0,0,0,0,0,..BitConverter.GetBytes(amount)]);
            }
            else throw new GuildOpException("无效红包请求");
            book=_store.ReadGuildBook();
            if(book.Guilds.FirstOrDefault(x=>x.Id==g.Id) is {} updatedGuild)
                foreach(var peer in OnlineGuildSessions(updatedGuild))await EnvelopeCountAsync(peer,updatedGuild,book,now);
        }
        catch(Exception ex) when(ex is GuildOpException or DecoderFallbackException)
        {
            uint code=ex is GuildOpException e && e.Code>0?e.Code:1u;
            await Reply(op==1774?Result(code):op==1297?[1,34,0,0,0,..new byte[8]]:Packets.Fail(34));
        }
    }
}
