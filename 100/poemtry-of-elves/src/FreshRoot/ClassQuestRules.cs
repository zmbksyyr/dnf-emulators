using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// Grouped from the V34 quest definitions. Quest IDs are not consecutive by class.
// Keep real quest completion independent from completion tickets.
internal static class ClassQuestRules
{
    internal static readonly uint[] SecondFinal = [4929,4933,4937,4941,4945,4949,4953,4957,4961,4965,4969,4973,4977,4981,4985,4989,4993,4997,5006,5010,5014,5018,5022,5026,5030,5034,5038,5042,5046,5050,5054,5058,5062,5066,5070,5074,5078,5082,5086,5090,5094,5098,5102,5106,5110,5114,5118,5122,5126,5130,5134,5138,5142,5166,5172,5914,5920,6905,6911,6917,6923,12473,12600];
    private static readonly HashSet<uint> FirstFinal = [159,906,912,917,922,928,933,939,945,951,960,970,977,984,991,998,1688,2625,2641,2645,2680,2690,2694,2698,2916,2920,2924,2928,3068,3358,3359,3360,3361,3363,3364,3365,3366,3368,3369,3370,3371,3373,3374,3375,3376,3378,3379,3380,3381,3383,3384,3385,3386,3388,3389,3390,3391,3393,3394,3395,3396,3397,3399,3400,3401,3402,3404,3405,3406,3407,3409,3410,3411,3412,3414,3415,3416,3417,3419,3420,3421,3422,3423,3424,4085,4089,4626,4630,5156,5160,5310,5317,5324,5332,5336,5343,5347,5353,5681,5687,5835,5882,5886,6876,6877,6878,6879,6887,6891,6895,6899,7102,7103,7615,7621,7631,7637,12462,12463,12467,12498,12499,12594,12763,12774,12801,13106,13110];
    internal static int Stage(uint id) => FirstFinal.Contains(id) ? 1 : Array.BinarySearch(SecondFinal,id)>=0 ? 2 : 0;
    internal static int Slot(uint id) => id switch {649=>1,650=>2,2636=>16,_=>0};
    internal static bool CannotAbandon(uint id) => id is 6238 or 6239 or 6413 or 6420 or 6421 or 6422 or 6423 or 8660 or 8661 or 8662 or 8663 or 8664 or 8665 or 8666 or 8667 or 8668 or 8669 or 8670 or 8671 or 12313 or 12330 or 12434 or 12435 or 12735 or 12746 or 12786 or 12791 or 16001;
    internal static void AddTo(Dictionary<uint,QuestSeries.Rule> rules)
    {
        void Collect(uint[] ids, int[] needs)
        {
            foreach(var id in ids) rules[id]=new("collect",false,needs,[],[],[]);
        }
        void Kill(uint[] ids,int[][] targets)
        {
            foreach(var id in ids) rules[id]=new("kill",false,[],[],targets,[]);
        }
        Collect([156,903,909,914,919,925,930,936,942,948,957,967,974,981,988,995,1685,2617,2638,2642,2687,2691,2695,2913,2917,2921,2925,3065,4082,4086,4623,4627,5153,5157,5307,5314,5321,5329,5333,5340,5344,5350,5678,5684,5879,5883,6884,6888,6892,6896,7612,7618,7628,7634,12464,12591,12760,12771,12798,13103,13107],[3034,1000,3035,1000,3155,100,3150,100]);
        Collect([159,906,912,917,922,928,933,939,945,951,960,970,977,984,991,998,1688,2625,2641,2645,2690,2694,2698,2916,2920,2924,2928,3068,4085,4089,4626,4630,5156,5160,5310,5317,5324,5332,5336,5343,5347,5353,5681,5687,5882,5886,6887,6891,6895,6899,7615,7621,7631,7637,12467,12594,12763,12774,12801,13106,13110],[3052,10]);
        Collect([5143,5147,5162,5168,5301,5305,5313,5325,5337,5349,5357,5361,5365,5369,5373,5377,5381,5385,5389,5393,5397,5422,5437,5441,5568,5572,5576,5738,5792,5910,5916,6765,6769,6779,6783,6787,6791,6795,6799,6803,6807,6811,6815,6819,6823,6827,6831,6835,6839,6843,6847,6851,6855,6859,6863,6867,6871,6901,6907,6913,6919,12469,12596],[3051,10]);
        Collect([5145,5164,5170,5299,5303,5311,5319,5327,5339,5355,5359,5363,5367,5371,5375,5379,5383,5387,5391,5395,5399,5435,5439,5566,5570,5574,5736,5763,5912,5918,6763,6767,6777,6781,6785,6789,6793,6797,6801,6805,6809,6813,6817,6821,6825,6829,6833,6837,6841,6845,6849,6853,6857,6861,6865,6869,6873,6903,6909,6915,6921,12471,12598],[3052,40]);
        Collect([649],[0,150000,3033,1000,3036,1000]);
        Collect([650],[0,400000,3034,1000,3035,1000]);
        Collect([2636],[0,500000,3034,1000,3033,1000,3035,1000,3036,1000,10158964,5]);
        Kill([157,904,910,915,920,926,931,937,943,949,958,968,975,982,989,996,1686,2618,2639,2643,2688,2692,2696,2914,2918,2922,2926,3066,4083,4087,4624,4628,5154,5158,5308,5315,5322,5330,5334,5341,5345,5351,5679,5685,5880,5884,6885,6889,6893,6897,7613,7619,7629,7635,12465,12592,12761,12772,12799,13104,13108],[[53,62110,1,2]]);
        Kill([674],[[163,63021,1,2],[163,59018,1,2],[163,59046,1,2]]);
        Kill([675],[[82,61710,1,2],[82,56503,1,2],[82,56502,1,2]]);
        Kill([2635],[[311,63767,1,2],[314,63796,1,2]]);

        rules[8775]=new("play",false,[400000067],[],[],[]);
    }
}

public sealed partial class CharStore
{
    // Skills, career/slot, the actual quest and the debit share one character commit.
    private static string ApplyClassQuest(CharRow row, uint id, string state)
    {
        int slot=ClassQuestRules.Slot(id);
        if(slot!=0) return WithEquipSlotStat(state,GetEquipSlotStat(row)|slot);
        int stage=ClassQuestRules.Stage(id);
        if(stage==0) return state;
        int current=GetGrowType(row), branch=current&15;
        var profile=AwakeningProfiles.Get(row.Job,branch,stage);
        if(profile==null || (current>>4)!=stage-1 || row.Level<profile.MinLevel ||
            !QuestCatalog.CharacterEligible(row,id) ||
            (!profile.Quests.Contains(id) && !(id==3423 && row.Job==9 || id==3424 && row.Job==10)))return null;
        var root=JsonNode.Parse(state).AsObject();
        byte grow=(byte)((stage<<4)|branch);
        root["grow_type"]=grow;
        var skills=GetSkills(row);
        SkillBranches.Grant(skills,grow,row.Level,row.Job);
        return WithSkillsAndSpSpent(root.ToJsonString(),skills,GetSpSpent(row));
    }
}
