// V34 list/stackable.lst, [increase status type], [action type] and use restrictions.
// The two package wrappers and the five expedition items use their own native handlers.
using System.Collections.Generic;

namespace FreshRoot;

public static partial class GrowthCapsules
{
    private static Dictionary<long, Rule> BuildRules()
    {
        var map = new Dictionary<long, Rule>();
        void Add(Rule rule, params long[] ids)
        {
            foreach (var id in ids) map.Add(id, rule);
        }
        Add(new(Kind.Danjin, 0, 1, 99), 490026174);
        Add(new(Kind.Dimension, 100000, 100, 100), 490025157);
        Add(new(Kind.Dimension, 1000000, 100, 100), 490025158);
        Add(new(Kind.Dimension, 5000000, 100, 100), 490025159);
        Add(new(Kind.Fixed, 100000, 40, 70), 2749682);
        Add(new(Kind.Fixed, 100000, 40, 80), 2749909);
        Add(new(Kind.Fixed, 100000, 40, 84), 2683276);
        Add(new(Kind.Fixed, 1000000, 50, 84), 10006059);
        Add(new(Kind.Fixed, 1000000, 50, 85), 10015134, 10147584);
        Add(new(Kind.Fixed, 10000000, 50, 79), 10005057);
        Add(new(Kind.Fixed, 1400000, 60, 84), 10004615);
        Add(new(Kind.Fixed, 200000, 60, 84),
            10004614, 10004673, 10004674);
        Add(new(Kind.Fixed, 30000, 30, 84), 10002910);
        Add(new(Kind.Fixed, 300000, 40, 84), 10002954);
        Add(new(Kind.Fixed, 3000000, 50, 79), 10005054);
        Add(new(Kind.Fixed, 5000000, 50, 79), 10005055);
        Add(new(Kind.Fixed, 7000000, 50, 79), 10005056);
        Add(new(Kind.Honor, 10000000, 100, 100, RequireBranch: true), 10316681);
        Add(new(Kind.Jump, 100, 1, 85, Seria: true),
            490016725, 490017380, 490021617);
        Add(new(Kind.Jump, 100, 80, 99, Seria: true), 490024763);
        Add(new(Kind.Jump, 85, 1, 17, Seria: true, RequireBranch: true), 490704508);
        Add(new(Kind.Jump, 95, 1, 20, Seria: true, RequireBranch: true), 490707237, 490709666);
        Add(new(Kind.Jump, 95, 1, 85, Seria: true),
            490705633, 490710140, 490710655, 490711253);
        Add(new(Kind.Jump, 95, 1, 85, Seria: true, RequireBranch: true), 490705505);
        Add(new(Kind.Jump, 95, 85, 94, Seria: true, RequireBranch: true), 490704541);
        Add(new(Kind.Jump, 96, 50, 95, Jobs: 1536, Seria: true, RequireBranch: true), 490708927);
        Add(new(Kind.Jump, 96, 50, 95, Jobs: 32, Seria: true, RequireBranch: true), 490708220);
        Add(new(Kind.Jump, 96, 50, 95, Jobs: 32768, Seria: true, RequireBranch: true), 490708886);
        Add(new(Kind.Jump, 96, 50, 95, Jobs: 4096, Seria: true, RequireBranch: true), 490708329);
        Add(new(Kind.Jump, 96, 50, 95, Jobs: 8192, Seria: true, RequireBranch: true), 490708748);
        Add(new(Kind.Jump, 96, 80, 95, Seria: true),
            490017807, 490020132, 490022571, 490023260);
        Add(new(Kind.Pass, 5000, 1, 100), 490707105);
        Add(new(Kind.Percent, 1, 1, 75), 10003998);
        Add(new(Kind.Percent, 1, 1, 84), 490001460);
        Add(new(Kind.Percent, 1, 45, 84), 10006088);
        Add(new(Kind.Percent, 1, 50, 85), 490004781);
        Add(new(Kind.Percent, 1, 96, 99), 10313605);
        Add(new(Kind.Percent, 10, 1, 75), 10004000);
        Add(new(Kind.Percent, 10, 1, 80), 490016639);
        Add(new(Kind.Percent, 10, 1, 84),
            10006125, 10006689, 490000110, 490001933);
        Add(new(Kind.Percent, 10, 1, 85), 10006126);
        Add(new(Kind.Percent, 10, 45, 84), 10006090);
        Add(new(Kind.Percent, 10, 46, 50, Cooldown: 1000), 490013852);
        Add(new(Kind.Percent, 10, 50, 55, Cooldown: 1000), 490013853);
        Add(new(Kind.Percent, 10, 50, 85), 490008444);
        Add(new(Kind.Percent, 10, 50, 99),
            490018154, 490021246, 490021348, 490022099, 490023529, 490023719, 490024423, 490025405);
        Add(new(Kind.Percent, 10, 55, 60, Cooldown: 1000), 490013854);
        Add(new(Kind.Percent, 10, 60, 65, Cooldown: 1000), 490013855);
        Add(new(Kind.Percent, 10, 65, 70, Cooldown: 1000), 490013856);
        Add(new(Kind.Percent, 10, 70, 75, Cooldown: 1000), 490013857);
        Add(new(Kind.Percent, 10, 70, 89), 490013133);
        Add(new(Kind.Percent, 10, 70, 94, Cooldown: 1000), 490013628);
        Add(new(Kind.Percent, 10, 75, 80, Cooldown: 1000), 490013858);
        Add(new(Kind.Percent, 10, 80, 85, Cooldown: 1000), 490013859);
        Add(new(Kind.Percent, 10, 80, 99), 490018541);
        Add(new(Kind.Percent, 10, 80, 99, Cooldown: 1000), 490016230);
        Add(new(Kind.Percent, 10, 85, 90, Cooldown: 1000), 490013860);
        Add(new(Kind.Percent, 10, 85, 94), 490014012);
        Add(new(Kind.Percent, 10, 85, 99), 490016514);
        Add(new(Kind.Percent, 10, 85, 99, Cooldown: 1000), 490016798);
        Add(new(Kind.Percent, 10, 86, 86), 10315098);
        Add(new(Kind.Percent, 10, 90, 94), 490013209, 490016562);
        Add(new(Kind.Percent, 10, 90, 94, Cooldown: 1000), 490013132);
        Add(new(Kind.Percent, 10, 90, 99),
            490019202, 490019305, 490708803);
        Add(new(Kind.Percent, 10, 92, 94), 10306593);
        Add(new(Kind.Percent, 10, 95, 97), 490014661, 490016399);
        Add(new(Kind.Percent, 10, 95, 99), 490017013);
        Add(new(Kind.Percent, 10, 97, 98), 490016842);
        Add(new(Kind.Percent, 15, 1, 99), 490017313);
        Add(new(Kind.Percent, 15, 95, 99), 490017020);
        Add(new(Kind.Percent, 20, 1, 80), 490016637);
        Add(new(Kind.Percent, 20, 1, 99, Cooldown: 1000), 490017640, 490023649);
        Add(new(Kind.Percent, 20, 50, 99), 490019845);
        Add(new(Kind.Percent, 20, 50, 99, Cooldown: 1000),
            490019678, 490019799, 490019856, 490019902, 490019920, 490020038, 490020704, 490021432,
            490021709, 490021723, 490021783, 490021961);
        Add(new(Kind.Percent, 20, 80, 99), 490018600, 490020319);
        Add(new(Kind.Percent, 20, 85, 94), 490013989);
        Add(new(Kind.Percent, 20, 85, 94, Cooldown: 1000), 490014703, 490016051);
        Add(new(Kind.Percent, 20, 85, 99, Cooldown: 1000), 490016981, 490018623);
        Add(new(Kind.Percent, 20, 90, 94), 490014011);
        Add(new(Kind.Percent, 20, 90, 94, Cooldown: 1000), 490013861);
        Add(new(Kind.Percent, 20, 90, 95), 490018507);
        Add(new(Kind.Percent, 20, 90, 95, Cooldown: 1000), 490019365);
        Add(new(Kind.Percent, 20, 90, 99), 490019192, 490708804);
        Add(new(Kind.Percent, 20, 90, 99, Cooldown: 1000), 490019317);
        Add(new(Kind.Percent, 20, 95, 96, Cooldown: 1000), 490016844);
        Add(new(Kind.Percent, 20, 95, 97, Cooldown: 1000), 490016420);
        Add(new(Kind.Percent, 20, 95, 99), 490016559);
        Add(new(Kind.Percent, 20, 96, 96, Cooldown: 1000), 490014523);
        Add(new(Kind.Percent, 20, 96, 97), 490017088);
        Add(new(Kind.Percent, 20, 98, 98, Cooldown: 1000), 490014524);
        Add(new(Kind.Percent, 25, 80, 94, Cooldown: 1000), 490014050);
        Add(new(Kind.Percent, 3, 1, 75), 10003999);
        Add(new(Kind.Percent, 3, 96, 99), 10313510);
        Add(new(Kind.Percent, 30, 1, 85), 490005934);
        Add(new(Kind.Percent, 30, 1, 99), 490023735);
        Add(new(Kind.Percent, 30, 45, 84), 10006091);
        Add(new(Kind.Percent, 30, 50, 99), 490021255);
        Add(new(Kind.Percent, 30, 50, 99, Cooldown: 1000),
            490022109, 490023143, 490023538, 490024431, 490025412);
        Add(new(Kind.Percent, 30, 80, 96, Cooldown: 1000),
            490015846, 490017100, 490017253);
        Add(new(Kind.Percent, 30, 90, 94, Cooldown: 1000), 490014722);
        Add(new(Kind.Percent, 30, 90, 95, Cooldown: 1000), 490014723);
        Add(new(Kind.Percent, 30, 95, 97, Cooldown: 1000), 490014724);
        Add(new(Kind.Percent, 30, 95, 99), 490016563);
        Add(new(Kind.Percent, 4, 45, 84), 10006089);
        Add(new(Kind.Percent, 4, 96, 99), 10313511);
        Add(new(Kind.Percent, 5, 1, 80), 490016638);
        Add(new(Kind.Percent, 5, 1, 84), 490001864);
        Add(new(Kind.Percent, 5, 1, 94, Cooldown: 1000), 490014599);
        Add(new(Kind.Percent, 5, 45, 84), 10006092);
        Add(new(Kind.Percent, 5, 50, 99),
            490021237, 490022091, 490023521, 490024417, 490025400);
        Add(new(Kind.Percent, 5, 90, 94), 490016561);
        Add(new(Kind.Percent, 5, 90, 95), 490016742);
        Add(new(Kind.Percent, 5, 94, 98, Cooldown: 1000), 490014585);
        Add(new(Kind.Percent, 5, 95, 97), 490014638, 490016391);
        Add(new(Kind.Percent, 5, 95, 99), 490017006, 490017030);
        Add(new(Kind.Percent, 50, 1, 84), 490005777);
        Add(new(Kind.Percent, 50, 1, 85), 490005933);
        Add(new(Kind.Percent, 50, 50, 90, Cooldown: 1000), 490012996);
        Add(new(Kind.Percent, 50, 50, 99, Cooldown: 1000),
            490019064, 490019686, 490019709, 490020411, 490021736, 490021944);
        Add(new(Kind.Percent, 50, 80, 99, Cooldown: 1000), 490018787);
        Add(new(Kind.Percent, 50, 80, 99, Jobs: 8, Cooldown: 1000), 490018788);
        Add(new(Kind.Percent, 50, 85, 90, Cooldown: 1000), 490014230);
        Add(new(Kind.Percent, 50, 85, 94), 490704391);
        Add(new(Kind.Percent, 50, 85, 94, Cooldown: 1000), 490014340, 490015972);
        Add(new(Kind.Percent, 50, 90, 94), 490705061);
        Add(new(Kind.Percent, 50, 95, 99),
            490016560, 490706636, 490707010, 490708240);
        Add(new(Kind.Percent, 50, 96, 99), 490706421);
        Add(new(Kind.Percent, 50, 96, 99, Cooldown: 1000), 490016948, 490018094);
        Add(new(Kind.Percent, 61, 80, 96, Cooldown: 1000), 490706328);
        Add(new(Kind.Percent, 70, 1, 84), 490002788);
        Add(new(Kind.Percent, 8, 1, 84), 490001459);
        Add(new(Kind.Rift, 0, 1, 84), 10099821);
        Add(new(Kind.Rift, 0, 55, 84), 10100300);
        Add(new(Kind.Training, 1, 1, 100), 10317080);
        return map;
    }

    private static int DanjinAmount(int level) => level switch
    {
        >= 1 and <= 16 => 103_300,
        >= 17 and <= 45 => 1_400_000,
        >= 46 and <= 54 => 5_030_000,
        >= 55 and <= 84 => 11_910_000,
        >= 85 and <= 88 => 94_500_000,
        >= 89 and <= 93 => 117_800_000,
        >= 94 and <= 99 => 119_750_000,
        _ => 0
    };

    // etc/honorlevel.etc, [honor expert exp table], indexed by destination level.
    private static readonly long[] HonorCost =
    [
        0,
        1000000, 1040000, 1081600, 1124864, 1169858, 1216652, 1265319, 1315931,
        1368569, 1423311, 1480244, 1539454, 1601032, 1665073, 1731676, 1800943,
        1872981, 1947900, 2025816, 2106849, 2191123, 2278768, 2369918, 2464715,
        2563304, 2665836, 2772469, 2883368, 2998703, 3118651, 3243397, 3373133,
        3508058, 3648381, 3794316, 3946088, 4103932, 4268089, 4438813, 4616365,
        4801020, 4993061, 5192783, 5400495, 5616515, 5841175, 6074822, 6317815,
        6570528, 6833349, 7106683, 7390950, 7686588, 7994052, 8313814, 8646366,
        8992221, 9351910, 9725986, 10115026, 10519627, 10940412, 11378029, 11833150,
        12306476, 12798735, 13310684, 13843112, 14396836, 14972709, 15571618, 16194483,
        16842262, 17515952, 18216591, 18945254, 19703064, 20491187, 21310834, 22163268,
        23049799, 23971791, 24930662, 25927889, 26965004, 28043604, 29165349, 30331963,
        31545241, 32807051, 34119333, 35484106, 36903470, 38379609, 39914794, 41511385,
        43171841, 44898715, 46694663, 48562450, 50504948, 52525146, 54626151, 56811198,
        59083645, 61446991, 63904871, 66461066, 69119508, 71884289, 74759660, 77750047,
        80860049, 84094451, 87458229, 90956558, 94594820, 98378613, 102313758, 106406308,
        110662560, 115089063, 119692625, 124480330, 129459544, 134637925, 140023442, 145624380,
        151449355, 157507329, 163807623, 170359928, 177174325, 184261298, 191631750, 199297020,
        207268900, 215559657, 224182043, 233149325, 242475298, 252174309, 262261282, 272751733,
        283661803, 295008275, 306808606, 319080950, 331844188, 345117955, 358922674, 373279581,
        388210764, 403739194, 419888762, 436684313, 454151685, 472317753, 491210463, 510858881,
        531293237, 552544966, 574646765, 597632635, 621537941, 646399459, 672255437, 699145654,
        727111481, 756195940, 786443777, 817901529, 850617590, 884642293, 920027985, 956829104,
        995102269, 1034906359, 1076302614, 1119354718, 1164128907, 1210694063, 1259121826, 1309486699,
        1361866167, 1416340814, 1472994446, 1531914224, 1593190793, 1656918425, 1723195162, 1792122969,
        1863807887, 1938360203, 2015894611, 2096530395, 2180391611, 2267607276, 2358311567, 2452644029,
        2550749791, 2652779782, 2758890974, 2869246613, 2984016477, 3103377136, 3227512222, 3356612710,
        3490877219, 3630512308, 3775732800, 3926762112, 4083832597, 4247185900, 4417073336, 4593756270,
        4777506521, 4968606782, 5167351053, 5374045095, 5589006899, 5812567175, 6045069862, 6286872656,
        6538347563, 6799881465, 7071876724, 7354751793, 7648941864, 7954899539, 8273095521, 8604019341,
        8948180115, 9306107320, 9678351613, 10065485677, 10468105104, 10886829308, 11322302481, 11775194580,
        12246202363, 12736050458, 13245492476, 13775312175, 14326324662, 14899377649, 15495352755, 16115166865,
        16759773540, 17430164481, 18127371060, 18852465903, 19606564539, 20390827121, 21206460205, 22054718614,
        22936907358, 23854383653, 24808558999, 25800901359, 26832937413, 27906254910, 29022505106, 30183405310,
        31390741523, 32646371184, 33952226031, 35310315072, 36722727675, 38191636782, 39719302253, 41308074344,
        42960397317, 44678813210, 46465965738, 48324604368, 50257588543, 52267892084, 54358607768, 56532952079,
        58794270162, 61146040968, 63591882607, 66135557911, 68780980228, 71532219437, 74393508214, 77369248543,
        80464018485, 83682269747, 87028929235, 90509120437, 94128171267, 97891622226, 101805234878, 105875000675,
        110107150127, 114508162342, 119084774945, 123843994390, 128793106692, 133939688574, 139291619073, 144857091599,
        150644626479,
    ];
}
