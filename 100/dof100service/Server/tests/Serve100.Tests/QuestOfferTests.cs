using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class QuestOfferTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Quest offers actual PVF: first awakening entry by branch and dedicated self awakening",Independent);
        yield return("Quest completion window shows only gains and clears replaced main bag slots",Window);
        yield return("Quest offers actual PVF: third awakening entry, Albert lesson and ended side conversations",Offers);
    }
    private static Task Window()
    {
        LocalItemAsset Item(ushort slot,uint id,uint count,byte location=0)=>new(Guid.NewGuid(),
            new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,1,new string('A',64)),count,location,slot,new(0,0),[],[]);
        var before=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[Item(121,500,100),Item(122,600,5),Item(123,800,7)]};
        var after=before with {Items=[Item(123,800,2),Item(122,700,3),Item(121,500,130),Item(0,500,4,45),Item(363,3033,8),Item(124,500,6,7)]};
        var gains=LocalQuestsRules.WindowGains(before,after);
        Check.Equal(2,gains.Length);
        Check.Equal(new LocalQuestWindowGain(121,500,30,false),gains[0]);
        Check.Equal(new LocalQuestWindowGain(122,700,3,true),gains[1]);
        Check.True(LocalQuestsRules.WindowGains(after,after).IsEmpty);
        var body=LocalQuestsPackets.Completed(100,250,gains.Select(g=>(g.Slot,g.Template,g.Count)).ToArray());
        Check.Equal(49,body.Length);Check.Equal((byte)2,body[10]);
        Check.Bytes(Convert.FromHexString("7900F40100001E000000"),body[11..21]);
        Check.Bytes(Convert.FromHexString("7A00BC02000003000000"),body[30..40]);
        return Task.CompletedTask;
    }
    private static Task Independent()
    {
        using var pvf=Pvf();var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var routes=quests.All.Where(q=>q.AdvancementChain==2).ToArray();
        var starts=routes.Where(q=>q.Grade=="achievement"&&q.Required is [[3427]]).ToArray();
        Check.Equal(60,starts.Length);
        ushort[] Open(LocalCharacter c)=>routes.Where(q=>LocalQuestsRules.AcceptanceIssue(c,q,quests)==null).Select(q=>q.Id).ToArray();
        foreach(var first in starts)
        {
            var target=first.Targets.Single();
            var hero=Actor(50,(byte)target.Grow) with {Job=(byte)target.Job};
            Check.True(Open(hero).SequenceEqual([first.Id]),$"Route {first.Id}");
            Check.True(Open(hero with {Level=49}).Length==0);
            Check.True(Open(Actor(50,(byte)(16+target.Grow)) with {Job=hero.Job}).Length==0);
            Check.True(LocalQuestsRules.AcceptanceIssue(hero,quests.Get(3428)!,quests)!=null);
        }
        Check.True(Open(Actor(50,0)).Length==0);
        foreach(var (job,id) in new (byte,ushort)[]{(9,2680),(10,5835)})
        {
            var hero=Actor(50,0) with {Job=job};
            Check.True(Open(hero).SequenceEqual([id]));
            Check.True(Open(hero with {Level=49}).Length==0);
            Check.True(Open(Actor(50,16) with {Job=job}).Length==0);
        }
        return Task.CompletedTask;
    }
    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
    private static LocalCharacter Actor(byte level,byte grow,params ushort[] cleared)
    {
        var c=TownRouteCatalogTests.Character(level,cleared) with {Job=0};
        return c with {Gameplay=c.Gameplay with {Initialized=true,Progression=c.Gameplay.Progression with {GrowType=grow}}};
    }
    private static LocalCharacter Clear(LocalCharacter c,ushort id)=>c with {Gameplay=c.Gameplay with
        {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(id,1)}}};

    private static Task Offers()
    {
        using var pvf=Pvf();var quests=new LocalQuestCatalog(pvf);quests.Prepare([355,2674,3145,3148,3156,4873,4875,6413,6420,12301,12313]);
        bool Open(LocalCharacter c,ushort id)=>LocalQuestsRules.AcceptanceIssue(c,quests.Get(id)!,quests) is null;
        var scroll=Actor(100,0x21);
        // 跳过剧情的二觉角色由 6413 拿卷轴，打完 12301 的另有 12313，两者互斥。
        Check.True(Open(scroll,6413)&&!Open(scroll,12313)&&Open(Clear(scroll,12301),12313));
        Check.True(quests.Get(6413)!.Rewards.Any(r=>r.Template==10313702));
        Check.True(Open(Clear(scroll,6413),6420)&&!Open(Clear(Clear(scroll,12301),6413),12313));

        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var lesson=quests.Get(355)!;Check.True(lesson.UnsupportedReason is null,$"355: {lesson.UnsupportedReason}");
        var student=LocalQuestsRules.Accept(Actor(50,0x11),assets,lesson,quests);
        Check.Equal(1u,LocalQuestsRules.Remaining(student,assets,lesson,quests));
        Check.Equal(0u,LocalQuestsRules.Remaining(Clear(student,2674),assets,lesson,quests));
        Check.True(!Open(Actor(34,0x11),355));

        foreach(ushort id in new ushort[]{4873,4875})
        {
            var quest=quests.Get(id)!;Check.Equal((ushort)3156,quest.HiddenAfter.Single());
            var ready=Actor(30,0x11,quest.Required.SelectMany(g=>g).ToArray());
            Check.True(Open(ready,id));Check.True(!Open(Clear(ready,3156),id));
            var taken=LocalQuestsRules.Accept(ready,assets,quest,quests);
            Check.True(Open(Clear(taken,3156),id));
        }
        return Task.CompletedTask;
    }
}
