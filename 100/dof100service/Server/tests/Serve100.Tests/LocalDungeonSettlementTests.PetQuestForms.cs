using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static Task PetQuestForms()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);
        (ushort Id,int Kind,byte Level,uint Source,int Next,uint Output,byte Start,uint Exp)[] cases=
        [
            (2102,2,32,63001,3,63002,32,918),
            (2104,5,36,63029,6,63030,36,1245),
            (2105,7,15,63003,8,63004,15,171),
            (2108,10,35,63020,11,63021,35,1158),
            (2109,13,35,63033,0,0,0,0),
            (2110,13,35,63033,0,0,0,0),
            (2111,13,35,63033,14,63034,35,1158),
            (2112,23,30,63037,24,63038,1,785),
            (20624,151,10,63189,152,63190,1,71),
            (20625,152,15,63190,154,63193,1,171),
            (20626,152,15,63190,156,63194,1,171),
            (20627,152,15,63190,153,63191,1,171),
            (20628,152,15,63190,155,63192,1,171)
        ];
        Check.Equal(cases.Length,quests.Prepare(cases.Select(row=>row.Id)));
        foreach(var row in cases)
        {
            var q=quests.Get(row.Id)!;
            var pet=q.PetQuest??throw new Exception($"Pet quest {row.Id} unbound: {q.UnsupportedReason}");
            Check.Equal(row.Kind,pet.Kind);
            Check.Equal(row.Level,pet.Level);
            Check.True(pet.Sources.SequenceEqual([row.Source])&&!pet.Sources.Contains(63007u));
            Check.Equal(row.Next,pet.Next);
            Check.Equal(row.Exp,pet.MinimumExp);
            if(row.Next==0)
            {
                Check.True(pet.Output is null&&q.Kind==LocalQuestKind.MeetNpc&&q.Data is [2 or 36]);
                continue;
            }
            Check.True(pet.Output is {Kind:LocalSpecialItemKind.Pet,WornSlot:26} output&&output.TemplateId==row.Output);
            Check.Equal(row.Start,pet.MinimumOutputLevel);
            Check.True(q.Rewards.IsEmpty&&q.RewardRows.IsEmpty);
            if(q.Kind==LocalQuestKind.Seeking)
                Check.True(q.Materials is [var material]&&material.Template==q.Data[0]&&material.Count==q.Data[1]);
            else Check.True(q.Kind==LocalQuestKind.ClearCondition&&q.Data is [153 or 42 or 7 or 21,-1]);
        }
        return Task.CompletedTask;
    }
}
