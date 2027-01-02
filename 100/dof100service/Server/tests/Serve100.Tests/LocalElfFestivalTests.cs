using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Game.LocalElfFestival;

namespace Serve100.Tests;

internal static class LocalElfFestivalTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("EV4180 elf defense 30 stages, reload, early victory and daily best",Song);
        yield return ("EV4182 tree proper clears, login, raid and threshold receipts",Tree);
        yield return ("EV4181 EV4188 workshop 35 recipes, quest flags and daily capacity",Gems);
        yield return ("EV4182 account document stale writer and cold read",Document);
        yield return ("EV4188 forest locked stage, first load timer, map doors, finish and replay",Forest);
        yield return ("EV2646 Sanctuary doors, Bhan, weekly mark exchange and missing choice box",Sanctuary);
        yield return ("EV4180 EV4181 EV4182 EV4188 EV2646 default off, GM links and absent PVF scenes",Switches);
        yield return ("EV4181 temporary N2 skill card, tier retention and untouched equipment",Cards);
    }
    private static readonly DateTimeOffset Now=new(2026,12,18,12,0,0,TimeSpan.FromHours(8));
    private static readonly LocalElfEvents All=new(true,true,true,true);
    private static Task Switches()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var scenes=LocalElfScenes.Detect(pvf);
        var towns=pvf.ReadIndex("town",1048576).Entries;
        if(!towns.ContainsKey(156))Check.True(!scenes.Town&&!scenes.Forest);
        if(!towns.ContainsKey(155))Check.True(!scenes.Sanctuary);
        long now=Now.ToUnixTimeSeconds();
        try
        {
            LocalFestivalCalendar.Load(null);
            Check.Equal(default(LocalElfEvents),LocalElfEvents.At(now));
            LocalFestivalCalendar.Load("""{"Overrides":[{"EventId":4188,"Mode":"on"},{"EventId":4181,"Mode":"on"}]}""");
            Check.Equal(new LocalElfEvents(false,false,false,true),LocalElfEvents.At(now));
            Check.True(LocalFestivalCalendar.Active(4179,now));
            LocalFestivalCalendar.Load("""{"Overrides":[{"EventId":4188,"Mode":"on"},{"EventId":10003,"Mode":"on"},{"EventId":2646,"Mode":"on"},{"EventId":4180,"Mode":"on"},{"EventId":4182,"Mode":"on"}]}""");
            Check.Equal(new LocalElfEvents(true,true,true,false,true),LocalElfEvents.At(now));
            Check.True(!LocalFestivalCalendar.Active(4179,now));
        }
        finally{LocalFestivalCalendar.Load(null);}
        return Task.CompletedTask;
    }
    private static readonly LocalElfRequest View=new(0,1,[],1);
    private static LocalElfRequest Claim(int group,int index)=>new(681,1,new PacketWriter().I32(4182).I32(group).I32(index).Bytes(),1);
    private static Task Song()
    {
        LocalElfRequest Wave(int action,Guid id=default,int kills=0)
        {
            var body=new byte[261];
            BitConverter.GetBytes(action).CopyTo(body,13);
            BitConverter.GetBytes(kills).CopyTo(body,257);
            return new(1955,0,body,1,true,Play:id);
        }
        Check.Throws<InvalidDataException>(()=>Plan(null,Wave(2) with {NearElder=false},Now,All));
        var state=Plan(null,Wave(2),Now,All);
        Check.Equal(981,state.Song!.Length);
        Check.Equal((byte)4,state.Song[4]);
        Check.Throws<InvalidDataException>(()=>Plan(state.State,Wave(2,state.Play),Now,All));
        var resumed=Plan(state.State,Wave(2),Now,All);
        Check.True(resumed.Play!=state.Play);
        Check.Equal((byte)4,resumed.Song![4]);
        state=resumed;
        int[] totals=[6,8,8,8,12,16,16,16,17,20,24,28,34,24,38,36,40,40,42,37,32,54,56,60,64,100,105,94,136,171];
        foreach(int count in totals)
        {
            int action=count==171?4:1;
            Check.Throws<InvalidDataException>(()=>Plan(state.State,Wave(action,state.Play,count),Now,All));
            state=Plan(state.State,Wave(0,state.Play),Now,All);
            Check.Throws<InvalidDataException>(()=>Plan(state.State,Wave(action,state.Play,count-1),Now,All));
            state=Plan(state.State,Wave(action,state.Play,count),Now,All);
            Check.Equal(9,state.Reply!.Length);
        }
        Check.Equal((Leaf,30),state.Mail.Single());
        Check.Equal(Guid.Empty,state.Play);
        Check.Equal((byte)30,state.Song![6]);
        state=Plan(state.State,Wave(2),Now,All);
        state=Plan(state.State,Wave(0,state.Play),Now,All);
        state=Plan(state.State,Wave(1,state.Play,6),Now,All);
        state=Plan(state.State,View,Now,All);
        Check.Equal(0,state.Mail.Count);
        Check.Equal(1,BitConverter.ToInt32(state.Tree!,13*5));
        Check.Equal((byte)5,Plan(state.State,View,Now.AddDays(1),All).Song![4]);
        return Task.CompletedTask;
    }
    private static Task Tree()
    {
        var s=Plan(null,View,Now,All);
        Check.Equal(238,s.Tree!.Length);
        Check.Throws<InvalidDataException>(()=>Plan(s.State,Claim(1,0),Now,All));
        Check.Throws<InvalidDataException>(()=>Plan(s.State,Claim(2,10),Now,All));
        for(int d=0;d<5;d++)
        {
            var time=Now.AddDays(d);
            var raw=Cleared(s.State,time,[new(5),new(5),new(5),new(20),new(20)],All);
            s=Plan(raw,Claim(1,0),time,All);
            Check.Equal((Leaf,10),s.Mail.Single());
            Check.Equal((byte)1,s.Tree![12]);
            Check.Throws<InvalidDataException>(()=>Plan(s.State,Claim(1,0),time,All));
            if(d==2)
            {
                s=Plan(s.State,Claim(2,2),time,All);
                Check.Equal((Leaf,150),s.Mail.Single());
                s=Plan(s.State,Claim(1,4),time,All);
                Check.Equal((Leaf,25),s.Mail.Single());
            }
        }
        Check.Equal(150,BitConverter.ToInt32(s.Tree!,234));
        var next=Now.AddDays(7);
        s=Plan(s.State,View,next,All);
        Check.Equal(0,BitConverter.ToInt32(s.Tree!,13));
        Check.Equal(1,BitConverter.ToInt32(s.Tree!,13*4));
        Check.Equal((byte)0,s.Tree![13*4+12]);
        Check.Equal((byte)1,s.Tree[13*10+12]);
        s=Plan(s.State,View,next.AddDays(1),All);
        s=Plan(s.State,View,next.AddDays(2),All);
        s=Plan(s.State,Claim(1,4),next.AddDays(2),All);
        Check.Equal((490025663u,1),s.Mail[1]);
        Check.Throws<InvalidDataException>(()=>Plan(s.State,Claim(1,4),next.AddDays(2),All));
        return Task.CompletedTask;
    }
    private static Task Gems()
    {
        var s=Plan(null,View,Now,All);
        Check.Equal(20,ForestMaps.Count());
        Check.Equal(1,BitConverter.ToInt32(s.Forest!,20));
        Check.Equal(3,BitConverter.ToInt32(Plan(s.State,View,Now.AddDays(4),All).Forest!,20));
        LocalElfRequest Craft(int mask)=>new(681,0,new PacketWriter().I32(4179).I32(mask).Bytes(),1,NearJeweler:true);
        Check.Throws<InvalidDataException>(()=>Plan(s.State,Craft(7),Now,All));
        Check.Throws<InvalidDataException>(()=>Plan(s.State,Craft(6),Now,All,(_,_)=>true));
        for(int mask=1;mask<128;mask++)
        {
            if(System.Numerics.BitOperations.PopCount((uint)mask)!=3)continue;
            s=Plan(s.State,Craft(mask),Now,All,(_,effects)=>effects.Length==4);
            Check.Equal(3,s.Costs.Count);
            Check.Equal(mask,BitConverter.ToInt32(s.Jewels!,5));
            Check.Throws<InvalidDataException>(()=>Plan(s.State,Craft(mask),Now,All,(_,_)=>true));
            s=Plan(s.State,Craft(0),Now,All);
        }
        Check.Equal((1UL<<35)-1,BitConverter.ToUInt64(s.Jewels!,9));
        Check.Equal((Leaf,300),Plan(s.State,Claim(2,7),Now,All).Mail.Single());
        return Task.CompletedTask;
    }
    private static async Task Document()
    {
        await using var f=await ActivityFixture.New("elf-account",(_,inner,_)=>inner);
        var state=Plan(null,View,Now,All);
        await f.Store.SaveElfFestivalAsync(f.Account,null,state.State,default);
        var raw=await f.Store.ReadElfFestivalAsync(f.Account,default);
        Check.Bytes(state.Tree!,Plan(raw,View,Now,All).Tree!);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>f.Store.SaveElfFestivalAsync(f.Account,null,"{}",default));
        Check.Equal(raw,await f.Store.ReadElfFestivalAsync(f.Account,default));
    }
    private static Task Sanctuary()
    {
        Check.True(SanctuaryEligible(400002112,0,100,0,0,q=>q==17000,q=>q==17001));
        Check.True(!SanctuaryEligible(400002112,0,100,0,0,q=>q==17000,_=>false));
        Check.True(!SanctuaryEligible(400002115,2,100,12999,0,_=>true,_=>false));
        Check.True(SanctuaryEligible(400002115,2,100,13000,0,_=>true,_=>false));
        Check.True(!SanctuaryBoss(400002113,0,400006477,407004400));
        Check.True(SanctuaryBoss(400002113,0,400006477,407004419));
        Check.True(!SanctuaryBoss(400002115,1,400006489,109013890));
        Check.True(SanctuaryBoss(400002115,1,400006507,109013890));
        var events=All with {Sanctuary=true};
        LocalElfRequest Buy(uint item,uint count=1)=>new(21,0,new PacketWriter().U32(item).U32(count)
            .U32(BhanShop).U32(Bhan).U8(0).Bytes(),1,NearBhan:true);
        var doors=SanctuaryDoors(id=>id==17001);
        Check.Equal(36,doors.Length);
        Check.Equal(400002115,BitConverter.ToInt32(doors));
        Check.Equal(400002113,BitConverter.ToInt32(doors,4));
        Check.Equal(1,BitConverter.ToInt32(doors,20));
        Check.Throws<InvalidDataException>(()=>Plan(null,Buy(490026540),Now,events));
        Check.Throws<InvalidDataException>(()=>Plan(null,Buy(490026420,2),Now,events));
        Check.Throws<InvalidDataException>(()=>Plan(null,Buy(490026352) with {NearBhan=false},Now,events));
        var first=Plan(null,Buy(490026420),Now,events);
        Check.Equal((Mark,120),first.Costs.Single());
        Check.Throws<InvalidDataException>(()=>Plan(first.State,Buy(490026420),Now.AddDays(1),events));
        Check.Equal((Mark,120),Plan(first.State,Buy(490026420),Now.AddDays(7),events).Costs.Single());
        Check.Equal((Mark,9),Plan(null,Buy(490026352,3),Now,events).Costs.Single());
        return Task.CompletedTask;
    }
    private static Task Cards()
    {
        var raw=new byte[119];
        BitConverter.GetBytes(3601u).CopyTo(raw,14);
        raw[18]=2;
        var stats=new byte[LocalEntryPackets.StatsBytes];
        BitConverter.GetBytes(1000u).CopyTo(stats,68);
        var source=new LocalCharacterView(1,"测试",0,100,0,1,stats,true){Worn=[new(12,101550507,1,10,raw)]};
        foreach(var (set,card) in new[]{(19,490851483u),(36,490851485u),(42,490851486u)})
        {
            var result=LocalElfJewelProjection.Apply(source,set)!;
            Check.Equal(card,BitConverter.ToUInt32(result.Worn.Single().Raw119,14));
            Check.Equal((byte)2,result.Worn.Single().Raw119[18]);
            Check.Equal(set==19?1200u:1000u,BitConverter.ToUInt32(result.Stats,68));
            Check.Equal((ushort)(set==19?0:360),BitConverter.ToUInt16(result.Stats,66));
        }
        Check.Equal(3601u,BitConverter.ToUInt32(raw,14));
        Check.Equal(1000u,BitConverter.ToUInt32(stats,68));
        Check.True(LocalElfJewelProjection.Apply(source,35)==null);
        raw[18]=4;
        Check.True(LocalElfJewelProjection.Apply(source,19)==null);
        return Task.CompletedTask;
    }
    private static async Task Forest()
    {
        var items=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("forest-first",(store,inner,clock)=>new LocalElfFestivalExecutor(store,items.Get,inner,clock));
        var actor=f.Account.Selected! with {Town=156,Area=0,Revision=f.Account.Selected.Revision+1};
        using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=actor,Characters=[actor]},false,default))
        {save.Commit();await f.Reseed(save.Proposed);}
        LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":10003,"Mode":"on"},{"EventId":4188,"Mode":"on"},{"EventId":4182,"Mode":"on"}]}""");
        try
        {
            ushort serial=0;
            async Task<LocalElfForestOutcome> Send(LocalElfForestCommand command,string expected)
            {
                var result=(LocalElfForestOutcome)(await f.Session.SubmitAsync(command with {Sequence=++serial})).Outcome!;
                Check.True(result.Status==expected,$"Expected forest {expected}, got {result.Status}: {result.Error}");
                return result;
            }
            await Send(new(16,0,500000003),"Rejected");
            await Send(new(16,0,500000002),"Entered");
            Check.Equal(45,(await Send(new(37,0),"Loaded")).Seconds);
            await Send(new(37,0),"Rejected");
            await Send(new(45,0,X:5,Y:3),"Rejected");
            foreach(var (x,y) in new (byte,byte)[]{(1,0),(2,0),(2,1),(2,2),(2,3),(2,4),(3,4),(4,4),(4,3),(5,3)})
            {
                await Send(new(45,0,X:x,Y:y),"Moved");
                Check.Equal(0,(await Send(new(37,0),"Loaded")).Seconds);
            }
            var body=new byte[74];
            BitConverter.GetBytes(435u).CopyTo(body,0);
            BitConverter.GetBytes(actor.Id).CopyTo(body,4);
            var kill=new LocalElfForestCommand(39,0,Kill:new(435,actor.Id,[..body]));
            await Send(kill,"Cleared");
            await Send(kill,"Rejected");
            await Send(new(46,0),"Result");
            await Send(new(46,0),"Rejected");
            Check.Equal(490025700u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Template.TemplateId);
            var cold=Plan(await f.Store.ReadElfFestivalAsync(f.Account,default),View,f.Time.Now,All);
            Check.Equal((byte)1,cold.Forest![0]);
            Check.Equal(0,BitConverter.ToInt32(cold.Forest!,20));
            Check.Equal(1,BitConverter.ToInt32(cold.Tree!,26));
        }
        finally{LocalFestivalCalendar.Load(null);}
    }
}
