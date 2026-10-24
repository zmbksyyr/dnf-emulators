using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineQuestDropTests
{
    private static readonly ushort[] MissionSupported=[6394,7921,7989,7993];
    private static readonly uint[] MissionItems=[10312155,10164956,10164957,10164958,10164959,10162991,10162992,10162993,10162994];
    private static Task MissionGrammar()
    {
        string text=Text().Replace("`[epic]`","`[mission]`",StringComparison.Ordinal);
        foreach(ushort id in MissionSupported)
        {
            var q=LocalQuestCatalog.Parse(id,text);Check.Equal("mission",q.Grade);
            Check.Equal(LocalQuestKind.Seeking,q.Kind);Check.Equal(1,q.DropRules.Length);
            var run=LocalDungeonState.Empty with {Definition=new(14,1,0,0,0,new(0,0,1,[]))};
            LocalQuestsRules.RequireDungeonObjective(q,run);
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(q,run with {Definition=run.Definition! with {Id=15}}));
        }
        foreach(string grade in new[]{"daily mission","normaly repeat","daily","special"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(7921,text.Replace("`[mission]`",$"`[{grade}]`",StringComparison.Ordinal)));
        foreach(string field in new[]{"[event]\n1\n","[account quest]\n","[expert job type]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(7921,text+field));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,text));
        return Task.CompletedTask;
    }
    private static Task MissionTemplates()
    {
        const string text="[name]\n`collection`\n[grade]\n1\n[rarity]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[weight]\n10\n[icon]\n`Item\\stackable\\quest.img` 35\n[stackable type]\n`[quest]` 2\n[move wav]\n`PAPER_TOUCH`\n";
        foreach(uint id in MissionItems)
        {
            string source=id==10312155?text+"[price]\n300\n":text;
            var t=LocalPvfItemTemplates.Parse(id,false,source,new('C',64));
            Check.Equal(LocalItemKind.Stackable,t.Kind);Check.Equal((ushort)177,t.FirstBagSlot);Check.Equal((ushort)232,t.LastBagSlot);
            Check.True(t.ResourceExpiration is null&&LocalItemRules.ValidTemplate(t));
            foreach(string invalid in new[]{source.Replace("`[quest]` 2","`[material]` 2",StringComparison.Ordinal),
                source.Replace("`[trade]`","`[account]`",StringComparison.Ordinal),source+"[action type]\n`[use]`\n",
                source+"[stackable type]\n`[quest]` 2\n",source+"[stack in account common item inventory]\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,new('C',64)));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10164956,true,text,new('C',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(999,false,text,new('C',64)));
        return Task.CompletedTask;
    }
    private static Task ActualMissions()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare(MissionSupported);
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.MaterialTemplateIds);
        Check.True(catalog.MaterialTemplateIds.ToHashSet().SetEquals(MissionItems));
        foreach(ushort id in MissionSupported)
        {
            var q=catalog.Get(id)!;Check.True(q is {UnsupportedReason:null,Kind:LocalQuestKind.Seeking,Grade:"mission"},$"mission{id}");
            Check.Equal(1,q.Required.Length);Check.Equal(1,q.Required[0].Length);Check.Equal((ushort)(id-1),q.Required[0][0]);
            Check.True(q.DropRules.All(r=>r.EnemyKind==1&&r.Difficulty==-1&&q.DestinationDungeons.Contains(r.Dungeon)));
            foreach(var material in q.Materials)
            {
                var template=items.Get(material.Template)!;
                Check.True(template is {FirstBagSlot:177,LastBagSlot:232,ResourceExpiration:null,Kind:LocalItemKind.Stackable});
                Check.True(q.DropRules.Any(r=>r.Template==material.Template));
            }
            var run=LocalDungeonState.Empty with {Definition=new((uint)q.DestinationDungeons.Single(),1,0,0,0,new(0,0,1,[]))};
            LocalQuestsRules.RequireDungeonObjective(q,run);
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(q,run with {Definition=run.Definition! with {Id=14}}));
        }
        Check.Equal(new LocalQuestDropRule(56470,1,291100435,-1,10312155,1,100,1),catalog.Get(6394)!.DropRules.Single());
        var power=catalog.Get(7921)!;
        Check.True(power.DropRules.SequenceEqual(new LocalQuestDropRule[]{
            new(64017,1,102,-1,10164956,1,100,1),new(61633,1,102,-1,10164957,1,100,1),
            new(61635,1,102,-1,10164958,1,100,1),new(56470,1,102,-1,10164959,1,100,1)}));
        var town=catalog.Get(7989)!;Check.Equal(18,town.DropRules.Length);Check.Equal(15U,town.Materials.Single().Count);
        Check.True(town.DropRules.Take(9).SequenceEqual(town.DropRules.Skip(9)));
        Check.True(town.DropRules.Take(9).Select(r=>r.Rate).SequenceEqual(new byte[]{70,50,70,100,50,50,50,50,100}));
        var city=catalog.Get(7993)!;Check.Equal(18,city.DropRules.Length);
        Check.True(city.DropRules.Take(9).SequenceEqual(city.DropRules.Skip(9)));
        Check.True(city.Materials.All(m=>m.Count==5));Check.True(city.DropRules.All(r=>r.MaximumHeld==10));
        Check.Equal(4,city.DropRules.Count(r=>r.Count==2&&r.Rate==100));
        return Task.CompletedTask;
    }
}
