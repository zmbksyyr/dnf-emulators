using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalGmAcquisitionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM zero durability weapons retain resource zero while other invalid equipment remains rejected",ZeroDurability);
        yield return("GM timed intact sources retain expiry on replay and pet consumables use their real container",TimedSources);
        foreach(var test in ZeroDurabilityMigrationTests.Cases())yield return test;
    }
    private static Task ZeroDurability()
    {
        const string text="[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[durability]\n0\n";
        var item=LocalPvfItemTemplates.ParseGm(33900,true,text,new string('A',64))!;
        Check.Equal((ushort)0,item.MaximumDurability);Check.True(LocalItemRules.ValidTemplate(item));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(33900,true,text.Replace("\n0\n","\n-1\n"),new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(33900,true,text.Replace("[weapon]","[coat]"),new string('A',64)));
        return Task.CompletedTask;
    }
    private static async Task TimedSources()
    {
        var f=await LocalGmGameTests.New("timed-acquisition");
        var now=new DateTimeOffset(2026,10,20,12,0,0,TimeSpan.FromHours(8));
        const string definition="[usable job]\n`[all]`\n[minimum level]\n60\n[attach type]\n`[account]`\n[stackable type]\n`[teleport potion]` 0\n[usable period]\n1\n";
        const string title="[equipment type]\n`[title name]`\n[title expiry date]\n";
        var timedTitle=LocalPvfItemTemplates.ParseGm(900000,true,title+"`2027-01-01 00:00:00`\n",new string('F',64))!;
        Check.Equal(new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),timedTitle.ResourceExpiration!.Value);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(900000,true,title+"1\n",new string('F',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.ParseGm(900000,true,"[equipment type]\n`[title name]`\n[usable period after unsealing]\n7\n",new string('F',64)));
        var template=LocalPvfItemTemplates.ParseGm(490701707,false,definition,new string('D',64))!;
        var pet=LocalPvfItemTemplates.ParseGm(10000002,false,definition.Replace("[teleport potion]","[creature expitem]"),new string('E',64))!;
        var executor=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),id=>id==template.TemplateId?template:id==pet.TemplateId?pet:null,
            new LocalGmPolicy(["local"]),new FoundationExecutor(),clock:()=>now);
        async Task<LocalGmOutcome> Run(LocalGmCommand c)=>(LocalGmOutcome)f.Apply(await executor.ExecuteAsync(c,f.Context,default)).Outcome!;
        var command=new LocalGmCommand("//item 490701707 111",Guid.NewGuid().ToString("N"));
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        var row=f.Assets.Items.Single();var before=f.Assets;
        Check.Equal(111U,row.Count);Check.Equal(now.AddDays(1).ToUnixTimeSeconds(),row.Attributes.ExpiresAt!.Value);
        Check.Equal(row.Attributes.ExpiresAt.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
        now=now.AddDays(2);Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);await f.ColdUnchanged(before);
        var feed=new LocalGmCommand("//item 10000002 7",Guid.NewGuid().ToString("N"));
        var granted=await Run(feed);Check.Equal(LocalGmStatus.Granted,granted.Result);Check.True(!granted.RefreshSpecialAssets);
        var food=f.Assets.Items.Single(i=>i.Template.TemplateId==pet.TemplateId);
        Check.Equal((byte)7,food.Location);Check.Equal((ushort)216,food.Slot);
        Check.Equal(LocalGmStatus.Replay,(await Run(feed)).Result);
        await f.ColdUnchanged(f.Assets);
    }
}
