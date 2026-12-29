// 改编自高木《插件管理器》1.4.0 随附修复，来源与使用范围见 1229-来源.md。
using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 115 圣遗物（启示指定）12 套的基础 11 件套库存登记与转换辅助。
/// 基础件为 [圣光悲悯/圣荣尊崇/.../君子慎独] 这些 115 史诗圣遗物部件。
/// </summary>
public static class Cn115HolyEquipmentCatalog
{
    private static readonly Dictionary<int, uint[]> BaseItemsBySet = new Dictionary<int, uint[]>
    {
        [16201] = new uint[] { 100061187, 100111156, 100161067, 100211090, 100261130, 100302064, 100313777, 100323663, 100346183, 100354369, 100391273 },
        [16202] = new uint[] { 100051403, 100101283, 100151222, 100201196, 100251234, 100302065, 100313778, 100323664, 100346184, 100354370, 100391274 },
        [16203] = new uint[] { 100051404, 100101284, 100151223, 100201197, 100251235, 100302066, 100313779, 100323665, 100346185, 100354371, 100391275 },
        [16204] = new uint[] { 100051405, 100101285, 100151224, 100201198, 100251236, 100302067, 100313780, 100323666, 100346186, 100354372, 100391276 },
        [16205] = new uint[] { 100051406, 100101286, 100151225, 100201199, 100251237, 100302068, 100313781, 100323667, 100346187, 100354373, 100391277 },
        [16206] = new uint[] { 100051407, 100101287, 100151226, 100201200, 100251238, 100302069, 100313782, 100323668, 100346188, 100354374, 100391278 },
        [16207] = new uint[] { 100051408, 100101288, 100151227, 100201201, 100251239, 100302070, 100313783, 100323669, 100346189, 100354375, 100391279 },
        [16208] = new uint[] { 100051409, 100101289, 100151228, 100201202, 100251240, 100302071, 100313784, 100323670, 100346190, 100354376, 100391280 },
        [16209] = new uint[] { 100061188, 100111157, 100161068, 100211091, 100261131, 100302072, 100313785, 100323671, 100346191, 100354377, 100391281 },
        [16210] = new uint[] { 100051410, 100101290, 100151229, 100201203, 100251241, 100302073, 100313786, 100323672, 100346192, 100354378, 100391282 },
        [16211] = new uint[] { 100051411, 100101291, 100151230, 100201204, 100251242, 100302074, 100313787, 100323673, 100346193, 100354379, 100391283 },
        [16212] = new uint[] { 100051412, 100101292, 100151231, 100201205, 100251243, 100302075, 100313788, 100323674, 100346194, 100354380, 100391284 }
    };

    private static readonly Dictionary<uint, int> SetByBaseItem = BaseItemsBySet
        .SelectMany(pair => pair.Value.Select(item => (item, pair.Key)))
        .ToDictionary(x => x.item, x => x.Key);

    public static IReadOnlyList<uint> AllBaseItems { get; } = BaseItemsBySet.Values.SelectMany(x => x).Distinct().ToArray();

    public static IReadOnlyCollection<int> SetIndices { get; } = BaseItemsBySet.Keys.ToArray();

    public static bool IsHolySetIndex(int setIndex) => BaseItemsBySet.ContainsKey(setIndex);

    public static uint[]? BaseItems(int setIndex) => BaseItemsBySet.TryGetValue(setIndex, out uint[]? items) ? items : null;

    public static bool IsBaseItem(uint item) => SetByBaseItem.ContainsKey(item);

    public static bool TryGetSet(uint item, out int setIndex) => SetByBaseItem.TryGetValue(item, out setIndex);
}
