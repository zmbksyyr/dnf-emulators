using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using static Serve100.Game.LocalNeoDimensionRules;

namespace Serve100.Tests;

internal static class NeoDimensionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV2631 NeoDimension relics, 13 gates, daily missions, store limits and replay",Rules);
        yield return("EV2631 NeoDimension missing scenery preserves assets and account book",Disabled);
        yield return("EV2631 NeoDimension simulated scenery, ticket debit, replays and durable relic book",Flow);
    }

    private static Task Rules()
    {
        var b=Read(null,1001);
        Check.True(b.Missions.Distinct().Count()==3&&b.ForDay(1001)==b);
        var saved=Read(JsonSerializer.Serialize(b),1001);
        Check.True(saved.Missions.SequenceEqual(b.Missions));
        Check.Throws<InvalidDataException>(()=>saved.ForDay(1000));
        Check.Equal(272,saved.Info(7).Length);
        Check.True(!CanEnter(b,7,100000734,1,false)&&CanEnter(b,7,100000734,1,true)&&!CanEnter(b,7,100000734,2,true));
        var random=new Random(11);
        for(uint map=100000734;map<=100000739;map++)
            for(int stage=1;stage<=13;stage++)
            {
                var drop=Roll(map,stage,true,random);
                Check.True(drop.Fragment==Fragment&&Source(drop.Ticket));
            }
        for(int i=1;i<=112;i++)Check.True(b.Store(i)?.Owned[i]==1);
        Check.True(b.Store(113)==null);
        var owned=Open(b,490024137).State;
        var locked=Apply(owned,7,1940,[..new byte[13],1,1],out _)!.After;
        Check.True(Apply(locked,7,1938,[..new byte[13],1,0],out _)==null);
        Check.True(Apply(owned,7,1939,[2,1,1,1,1],out _)==null&&owned.Owned[1]==1);
        var sale=Apply(owned,7,1939,[1,1,1],out _)!;
        Check.True(sale.Pieces==5&&sale.After.Owned[1]==0);
        var worn=Apply(owned,7,1938,[..new byte[13],1,0],out _)!.After;
        Check.True(worn.Power(7)==40&&worn.Power(8)==5&&worn.Info(7)[259]==1);
        Check.True(Apply(worn,7,1942,[..new byte[13],1,3,0,0,0,0],out _)==null);
        Check.True(Apply(worn,7,1942,[..new byte[13],1,2,1,1,0,0],out _)!.After.Info(7)[267]==2);
        var buy=new LocalNpcBuyCommand(1,490025084,1,Captain(false,1),Counter(false,1));
        var order=Buy(b,buy,false);
        Check.True(order.Cost==10&&order.Currency==Essence);
        Check.Throws<InvalidDataException>(()=>Buy(order.State,buy with {Npc=Captain(true,1),Shop=Counter(true,1)},true));
        Check.Equal(10u,Buy(order.State.ForDay(1008),buy,false).Cost);
        var token=Guid.NewGuid();
        var active=b with {Entries=new(){{7,new(token,[])}}};
        var paid=Finish(active,7,token,b.Missions[0],1,0,b.Day);
        Check.True(paid.Reward==490024569&&paid.State.Level==2&&paid.State.Exp==1507&&paid.State.Paid==1);
        Check.Throws<InvalidDataException>(()=>Finish(paid.State,7,token,b.Missions[0],1,0,b.Day));
        Check.True(Finish(active.ForDay(b.Day+1),7,token,b.Missions[0],1,0,b.Day).Reward==0);
        return Task.CompletedTask;
    }

    private static async Task Disabled()
    {
        await using var f=await ActivityFixture.New("neo-disabled",(store,inner,clock)=>
            new LocalNeoDimensionExecutor(store,new ActivityFixture.Templates(_=>false),inner,false,clock));
        var before=f.Assets;
        foreach(ushort opcode in new ushort[]{0,21,27,44,1938,1939,1940,1941,1942})
            Check.Equal("Rejected",(await f.Session.SubmitAsync(new LocalNeoDimensionCommand(opcode,1,Channel,[]))).Status);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default))&&f.Document("neo_dimension_2631")==null);
        if(Program.ExternalFixtures.Length==0)return;
        using var resources=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        bool hasTown=resources.ReadIndex("town",1048576).Entries.ContainsKey(Town);
        if(!hasTown)Check.True(!LocalNeoDimensionResources.Available(resources));
    }

    private static async Task Flow()
    {
        var items=new ActivityFixture.Templates(_=>false);
        LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":2631,"Mode":"on"}]}""");
        try
        {
            await using var f=await ActivityFixture.New("neo-relics",(store,inner,clock)=>
                new LocalNeoDimensionExecutor(store,items,inner,true,clock));
            const uint ticket=490024137;
            var actor=f.Account.Selected!;
            var quests=actor.Gameplay.Quests;
            var unlocked=actor with {Level=100,Gameplay=actor.Gameplay with {Quests=quests with {Cleared=quests.Cleared.SetItem(8891,1)}}};
            using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,unlocked,f.Assets,default))
            {save.Commit();await f.Reseed(save.ProposedAccount);}
            var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(items.Get(ticket)!,2,f.Time.Now));
            using(var add=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {add.Commit();await f.Reseed(add.ProposedAccount);}
            var slot=f.Assets.Items.Single(x=>x.Template.TemplateId==ticket).Slot;
            var open=new LocalNeoDimensionCommand(44,2,19,[]){Slot=slot,SourceItem=ticket};
            Check.Equal("View",(await f.Session.SubmitAsync(new LocalNeoDimensionCommand(0,1,19,[]))).Status);
            var result=(LocalNeoDimensionOutcome)(await f.Session.SubmitAsync(open)).Outcome!;
            Check.True(result.Status=="Changed",result.Reason??result.Status);
            Check.Equal("Rejected",(await f.Session.SubmitAsync(open)).Status);
            Check.Equal(1u,f.Assets.Items.Single(x=>x.Template.TemplateId==ticket).Count);
            var restored=Read(await f.Store.ReadNeoDimensionAsync(f.Account,default),LocalFestivalAttendanceRules.Day(f.Time.Now));
            Check.True(restored.Owned[1]==1&&restored.Missions.SequenceEqual(result.State!.Missions));
        }
        finally{LocalFestivalCalendar.Load(null);}
    }
}
