using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class QuestTicketResourceTests
{
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Ticket="[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n50\n[stackable type]\n`[etc]` 1\n[stack limit]\n100\n[attach type]\n`[trade]`\n[action type]\n`[first awaken clear]` 1 1\n[/action type]\n[use action packet]\n1\n[cool time]\n1000\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n[expiration date]\n`2030-11-30 06:00:00`\n";
    private const string Quest="[grade]\n`[side]`\n[job]\n`[all]`\n[grow type]\n-1\n[level]\n60 10000\n[type]\n`[unmigrated objective]`\n[int data]\n900 3\n[/int data]\n[reward type]\n`[slot expansion]`\n[reward int data]\n0\n[/reward int data]\n";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest ticket intact etc1 acquisition preserves expiration and isolates minimum0",Acquisition);
        yield return("Quest ticket resource action arguments restrictions and native identities remain frozen",Definitions);
        yield return("Quest ticket bounded gift dependency preparation exposes seven DPL rewards",Dependencies);
        yield return("Quest ticket metadata supports unimplemented objectives without relaxing ordinary quests",Metadata);
        yield return("Quest ticket action110 table preserves its own exclusions without broadening them",Policy);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Quest ticket actual675 empty prerequisite exception is bound to the original decoded source",MagicStonePrerequisite);}

    private static Task MagicStonePrerequisite()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        string text=resources.ReadText(resources.ReadIndex("quest",1024*1024).Entries[675],1024*1024);
        var quest=LocalQuestCatalog.ParseTicket(675,text);Check.True(quest.Required.IsEmpty);Check.True(quest.UnsupportedReason is null);
        Check.Equal((byte)65,quest.MinimumLevel);Check.Equal("佩戴魔法石的资格 (1/2)",quest.Name);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(676,text));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(675,text+"\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(675,text));
        return Task.CompletedTask;
    }

    private static Task Acquisition()
    {
        var acquired=LocalPvfGiftItemTemplates.Parse(490016728,false,Ticket,Hash);
        Check.Equal((byte)50,acquired.MinimumLevel);Check.Equal(Hash,acquired.ResourceHash);
        Check.True(acquired.PvfGiftItem);Check.Equal(1922220000L,acquired.ResourceExpiration!.Value);
        string third=Ticket.Replace("50\n[stackable type]","0\n[stackable type]",StringComparison.Ordinal)
            .Replace("[first awaken clear]` 1 1","[third awaken clear]` 0",StringComparison.Ordinal);
        var original=LocalQuestTicketResources.Parse(10314891,third,Hash);
        var template=LocalPvfGiftItemTemplates.Parse(10314891,false,third,Hash);
        Check.Equal((byte)0,original.MinimumLevel);Check.Equal((byte)1,template.MinimumLevel);
        Check.Equal(Hash,template.ResourceHash);Check.Equal((uint)241,original.NativeAction);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10314891,false,third,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(1_234_567,false,Ticket.Replace("first awaken clear","unknown effect",StringComparison.Ordinal),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(1_234_567,false,Ticket.Replace("1 1\n[/action type]","1 2\n[/action type]",StringComparison.Ordinal),Hash));
        return Task.CompletedTask;
    }

    private static Task Definitions()
    {
        string text=Ticket+"[maximum level]\n75\n[impossible jobs]\n`gun blader`\n[/impossible jobs]\n[unable use grow type]\n12 3 12 4\n[impossible contents]\n`hardcore mode` `ban redeemitem`\n[/impossible contents]\n[need material]\n490011834 180\n";
        var ticket=LocalQuestTicketResources.Parse(490016728,text,Hash);
        Check.Equal(LocalQuestTicketKind.FirstAwakening,ticket.Kind);Check.Equal((uint)119,ticket.NativeAction);
        Check.Equal((uint)1000,ticket.CooldownMilliseconds);Check.Equal((ushort)(1<<15),ticket.ImpossibleJobs);
        Check.Equal(2,ticket.UnableUseGrowTypes.Length);Check.Equal((byte)75,ticket.MaximumLevel);
        Check.True(ticket.UsablePlaces.SequenceEqual(new[]{"village","seria room"}));
        Check.Equal(new LocalQuestItemRequirement(490011834,180),ticket.PurchaseMaterials.Single());
        var any=LocalQuestTicketResources.Parse(490016730,Ticket.Replace("[first awaken clear]` 1 1","[any quest clear]` 674 649",StringComparison.Ordinal).Replace("[use action packet]\n1","[use action packet]\n0",StringComparison.Ordinal),Hash);
        Check.Equal((uint)130,any.NativeAction);Check.True(!any.ActionPacket);Check.True(any.Arguments.SequenceEqual(new uint[]{674,649}));
        foreach(string invalid in new[]{"`[any quest clear]` 649 649","`[any quest clear]` 0","`[epic quest clear]` 256","`[third awaken clear]` 1"})
            Check.Throws<InvalidDataException>(()=>LocalQuestTicketResources.Parse(123,Ticket.Replace("`[first awaken clear]` 1 1",invalid,StringComparison.Ordinal),Hash));
        Check.True(LocalQuestTicketResources.Parse(123,Ticket+"[unknown permission]\n1\n",Hash).UnsupportedReason is not null);
        return Task.CompletedTask;
    }

    private static Task Dependencies()
    {
        const uint box=490016727;
        uint[] ids=[490016728,490016729,490016730,490016731,490016732,490016733,490016791];
        var texts=new Dictionary<string,string>();var stackable=new Dictionary<long,string>{{box,"stackable/box.stk"}};
        string source="[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[booster]` 0\n[stack limit]\n100\n[attach type]\n`[trade]`\n[booster info]\n";
        foreach(uint id in ids)
        {
            string path=$"stackable/{id}.stk";stackable[id]=path;texts[path]=Ticket;
            source+=$"[etc]\n1 {id} 10000 1\n[/etc]\n";
        }
        texts["stackable/box.stk"]=source+"[/booster info]\n";
        var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",stackable},{"equipment",new Dictionary<long,string>()}});
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare([box]);
        Check.Equal(7,catalog.Tickets.Count);Check.Equal(8,catalog.Templates.Count);
        var definition=catalog.Get(box)!;var rewards=definition.RandomPools.SelectMany(pool=>pool.Entries).Select(entry=>entry.Reward).ToArray();
        Check.Equal(7,rewards.Length);Check.True(rewards.All(r=>r.Template is not null&&r.UnavailableReason is null));
        var frozen=catalog.Tickets;catalog.Prepare([box]);Check.True(frozen.SequenceEqual(catalog.Tickets));
        return Task.CompletedTask;
    }

    private static Task Metadata()
    {
        var q=LocalQuestCatalog.ParseTicket(649,Quest);
        Check.Equal("unmigrated objective",q.ObjectiveType);Check.Equal((byte)60,q.MinimumLevel);Check.Equal((byte)255,q.MaximumLevel);
        Check.Equal("slot expansion",q.RewardType);Check.Equal(0,q.RewardArguments.Single());Check.True(q.UnsupportedReason is null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(649,Quest));
        string qualifications="[pre required quest]\n674\n[/pre required quest]\n[pre required quest answer]\n100 1\n[/pre required quest answer]\n[collision quest]\n200\n[/collision quest]\n[disable quest clear]\n[impossible achievement quest]\n[isNotClear LevelUp System]\n";
        q=LocalQuestCatalog.ParseTicket(649,Quest+qualifications);
        Check.Equal((ushort)674,q.Required.Single().Single());Check.Equal(((ushort)100,(byte)1),q.Answers.Single());
        Check.Equal((ushort)200,q.Collisions.Single());Check.Equal(3,q.ProhibitedFlags.Length);
        Check.True(LocalQuestCatalog.ParseTicket(649,Quest+"[unknown qualification]\n1\n").UnsupportedReason is not null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(649,Quest+"[pre required quest]\n0\n[/pre required quest]\n"));
        string rewards=Quest.Replace("`[slot expansion]`","`[item]`",StringComparison.Ordinal).Replace("0\n[/reward int data]","0 100 40001 1 40002 `[job]` 15 3 2\n[/reward int data]",StringComparison.Ordinal);
        q=LocalQuestCatalog.ParseTicket(649,rewards);Check.Equal((uint)100,q.GoldAward);Check.Equal(2,q.RewardRows.Length);
        Check.Equal(15,q.RewardRows[1].Job);Check.Equal(3,q.RewardRows[1].Grow);Check.Equal(1,q.Rewards.Length);
        string emptyReward=Quest.Replace("`[slot expansion]`","",StringComparison.Ordinal)
            .Replace("0\n[/reward int data]","0 0\n[/reward int data]",StringComparison.Ordinal);
        q=LocalQuestCatalog.ParseTicket(975,emptyReward);Check.True(q.ProhibitedFlags.IsEmpty);Check.Equal(0u,q.GoldAward);
        Check.True(LocalQuestCatalog.ParseTicket(975,emptyReward.Replace("0 0\n[/reward int data]","0 1\n[/reward int data]",StringComparison.Ordinal)).ProhibitedFlags.Contains("reward type: "));
        string variant="[change depend on grow job]\n[character]\n`[creator mage]` -1 -1\n[name]\n`Variant name`\n[/change depend on grow job]\n";
        string named=Quest+"[name]\n`Root name`\n"+variant+variant.Replace("creator mage","demonic swordman",StringComparison.Ordinal);
        q=LocalQuestCatalog.ParseTicket(6420,named);Check.Equal("Root name",q.Name);Check.True(q.UnsupportedReason is null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(6420,named+"[name]\n`Duplicate root`\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(6420,Quest+variant.Replace("[/change depend on grow job]\n","",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(6420,Quest+"[/change depend on grow job]\n"));
        string hide=Quest+"[condition quest hide]\n3156\n[/condition quest hide]\n";
        q=LocalQuestCatalog.ParseTicket(649,hide);Check.Equal((ushort)3156,q.ConditionQuestHide.Single());
        Check.True(q.ProhibitedFlags.Contains("condition quest hide"));
        Check.True(LocalQuestCatalog.ParseTicket(4873,hide).ProhibitedFlags.Contains("condition quest hide"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicket(4873,hide.Replace("3156","0",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Policy()
    {
        var policy=LocalQuestCatalog.ParseTicketPolicy("[available quest grade]\n0\n[/available quest grade]\n[except quest index]\n649 650\n[/except quest index]\n[coupon item index]\n[/coupon item index]\n[level section reward]\n[/level section reward]\n",Hash);
        Check.Equal(0,policy.AvailableQuestGrades.Single());Check.True(policy.ExceptQuestIds.SequenceEqual(new ushort[]{649,650}));
        Check.True(policy.CouponItemIds.IsEmpty);Check.Equal(Hash,policy.ResourceHash);
        Check.True(LocalQuestCatalog.ParseTicket(649,Quest).UnsupportedReason is null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.ParseTicketPolicy("[except quest index]\n30000\n",Hash));
        return Task.CompletedTask;
    }
}
