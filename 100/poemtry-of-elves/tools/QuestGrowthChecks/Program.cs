using System;
using FreshRoot;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
}

Check(QuestGrowth.BoostExperience(0) == 0, "zero");
Check(QuestGrowth.BoostExperience(109) == 130, "round down");
Check(QuestGrowth.BoostExperience(uint.MaxValue) == uint.MaxValue, "saturation");
for (int p = 0; p <= 100; p++)
{
    Check(QuestGrowth.Chance(p, false) == p * 100, "base rate");
    Check(QuestGrowth.Chance(p, true) == Math.Min(10000, p * 120), "boosted rate");
    for (int i = 0; i < 100; i++)
        Check(QuestGrowth.Roll(p, false, () => i) == (i < p), "legacy draw");
}
Check(!QuestGrowth.Roll(0, true, () => throw new Exception()), "disabled");
Check(QuestGrowth.Roll(84, true, () => throw new Exception()), "guaranteed");
Check(QuestGrowth.Roll(50, true, () => 59), "bonus");
Check(!QuestGrowth.Roll(50, true, () => 60), "boundary");
Console.WriteLine("Quest growth checks passed");
Check(QuestGrowth.Chance(0,true,true)==0,"helper cannot enable disabled drops");
Check(QuestGrowth.Chance(50,false,true)==8000,"helper adds 30 points");
Check(QuestGrowth.Chance(50,true,true)==9000,"growth before helper");
Check(QuestGrowth.Chance(70,false,true)==10000,"helper guarantee");
Check(QuestGrowth.Chance(1,true,true)==3120,"fractional rate");
Console.WriteLine("Quest helper checks passed");
