using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static (int Price,int Value) EnvelopeTier(long item) => item switch
    {
        490003263=>(50000,50000),490003264=>(20000,19000),
        490003265=>(10000,9000),490003266=>(5000,4000),_=>(0,0)
    };
    private static long EnvelopeCost(List<(int Slot,long ItemId,long Count)> bag) =>
        bag.Sum(x=>checked(x.Count*EnvelopeTier(x.ItemId).Price));
    private static long EnvelopeDay(DateTimeOffset now) => (now.ToUnixTimeSeconds()+7200)/86400;
    internal static int EnvelopeSpent(CharRow row,DateTimeOffset now)
    {
        var root=JsonNode.Parse(row.StateJson)!;
        return root["guild_envelope_day"]?.GetValue<long>()==EnvelopeDay(now)
            ? Math.Clamp(root["guild_envelope_spent"]?.GetValue<int>()??0,0,50000):0;
    }
    internal static int TakenToday(GuildBook book,string account,DateTimeOffset now) =>
        book.Guilds.SelectMany(g=>g.Envelopes).SelectMany(e=>e.Claims)
            .Count(c=>c.Account==account && (c.When+7200)/86400==EnvelopeDay(now));

    internal (CharRow Row,int Value) SendEnvelope(CharRow actor,int item,int shares,DateTimeOffset now) =>
        GuildMutate<int>(actor,(book,own)=>{
            var guild=RequireGuild(own);
            long at=now.ToUnixTimeSeconds();
            int value=EnvelopeTier(item).Value;
            if(value<=0 || shares is <5 or >30 || guild.Envelopes.Count(e=>e.Until>at && e.Claims.Count<e.Shares)>=500)
                throw new GuildOpException("红包类型或份数无效");
            var bag=GetInventory(actor);
            var root=JsonNode.Parse(actor.StateJson)!.AsObject();
            var source=bag.FirstOrDefault(x=>x.ItemId==item && x.Count>0 && !EpicLocked(root,x.Slot));
            if(source.ItemId!=item || !EpicSpend(root,bag,source.Slot,item,1))throw new GuildOpException("没有可用的红包");
            guild.Envelopes.RemoveAll(e=>e.Until+86400<=at);
            int id=book.NextEnvelope;
            book.NextEnvelope=checked(id+1);
            guild.Envelopes.Add(new(id,item,actor.Name,shares,value,at+86400,new()));
            return (actor with {StateJson=WithInventory(root.ToJsonString(),bag)},id);
        });

    internal int TakeEnvelope(CharRow actor,int id,DateTimeOffset now) =>
        GuildMutate<int>(actor,(book,own)=>{
            var guild=RequireGuild(own);
            var gift=guild.Envelopes.FirstOrDefault(x=>x.Id==id);
            long at=now.ToUnixTimeSeconds();
            if(gift==null || !gift.Available(actor.AccountId,at) || TakenToday(book,actor.AccountId,now)>=5)
                throw new GuildOpException("红包已领取、失效或达到每日上限");
            int left=gift.Total-gift.Claims.Sum(c=>c.Amount), n=gift.Shares-gift.Claims.Count;
            if(left<n)throw new GuildOpException("红包余额有误");
            int amount=n==1?left:RandomNumberGenerator.GetInt32(1,Math.Min(left-n+2,2*left/n));
            gift.Claims.Add(new(actor.AccountId,actor.Name,amount,at));
            return (actor,amount);
        },amount=>amount).Value;

    private static string ProtectCircle(string key,string? existing=null)
    {
        byte[] salt=existing==null?RandomNumberGenerator.GetBytes(16):Convert.FromBase64String(existing.Split('.')[0]);
        var value=Rfc2898DeriveBytes.Pbkdf2(key,salt,100000,HashAlgorithmName.SHA256,32);
        return Convert.ToBase64String(salt)+"."+Convert.ToBase64String(value);
    }

    internal (Guild Guild,Guild.Circle Circle) EditCircle(CharRow row,uint action,int id,int target,string name,
        string text,bool secret,string password) =>
        GuildMutate<(Guild,Guild.Circle)>(row,(_,own)=>{
            var g=RequireGuild(own);
            int who=row.Id;
            var c=g.Circles.FirstOrDefault(x=>x.Id==id);
            if(action is <1 or >10 || (action!=1 && c==null))throw new GuildOpException("小组不存在",1);
            if(action is 2 or 3 or 4 or 5 or 6 or 9 or 10 && c!.Leader!=who && g.Master!=who)
                throw new GuildOpException("无管理权限",1);
            if(action is 1 or 4 && (name.Length==0 || name.Any(char.IsWhiteSpace) || name.Any(char.IsControl) ||
                g.Circles.Any(x=>x!=c && x.Name==name)))throw new GuildOpException("小组名无效",3);
            if(action is 1 or 5 && text.Any(char.IsControl))throw new GuildOpException("描述无效",3);
            if(action is 1 or 6 && secret && (password.Length is <1 or >4 || !password.All(char.IsAsciiLetterOrDigit)))
                throw new GuildOpException("密码无效",7);
            void Join(int user)
            {
                if(!g.Members.ContainsKey(user))throw new GuildOpException("不是公会成员",1);
                if(g.Circles.Any(x=>x.Users.Contains(user)))throw new GuildOpException("已在小组中",4);
                c!.Users.Add(user);
            }
            switch(action)
            {
                case 1:
                    if(g.Circles.Count>=10)throw new GuildOpException("小组数量已满",1);
                    c=new(){Id=g.NextCircle++,Leader=who,Name=name,Description=text,Access=secret?ProtectCircle(password):""};
                    Join(who);g.Circles.Add(c);break;
                case 2:g.Circles.Remove(c!);break;
                case 3:
                    if(!c!.Users.Contains(target))throw new GuildOpException("成员不存在",1);
                    c.Leader=target;break;
                case 4:c!.Name=name;break;
                case 5:c!.Description=text;break;
                case 6:c!.Access=secret?ProtectCircle(password):"";break;
                case 7:
                    if(c!.Access!="" && ProtectCircle(password,c.Access)!=c.Access)throw new GuildOpException("密码有误",7);
                    Join(who);break;
                case 8:
                    if(!c!.Users.Contains(who) || c.Leader==who && c.Users.Count>1)
                        throw new GuildOpException("请先转让组长",1);
                    g.LeaveCircle(who);break;
                case 9:Join(target);break;
                case 10:
                    if(c!.Leader==target || !c.Users.Remove(target))throw new GuildOpException("成员无效",1);
                    break;
            }
            return (row,(g,c!));
        }).Value;
}
