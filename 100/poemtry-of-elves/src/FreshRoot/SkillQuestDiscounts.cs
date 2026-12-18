using System;
using System.Collections.Generic;
namespace FreshRoot;

// PVF [sp discount quest] tables: completing quest 6413 discounts the SP cost
// of these skills. The client already prices batches with this discount, so the
// server must charge/refund the same amounts or bulk learning is rejected.
public static class SkillQuestDiscounts
{
	public const uint QuestId = 6413;
	private static readonly Dictionary<int, Dictionary<int, int[]>> Tables = new Dictionary<int, Dictionary<int, int[]>>
	{
		{ 0, new Dictionary<int, int[]> { {89, new int[] { 15 } }, {90, new int[] { 15 } }, {91, new int[] { 15 } }, {92, new int[] { 15 } }, {230, new int[] { 35 } }, {233, new int[] { 35 } }, {238, new int[] { 200, 100 } }, {239, new int[] { 35 } }, {242, new int[] { 200, 100 } }, {243, new int[] { 200, 100 } }, {244, new int[] { 35 } }, {245, new int[] { 200, 100 } }, {296, new int[] { 15 } }, {300, new int[] { 35 } }, {303, new int[] { 200, 100 } } } },
		{ 1, new Dictionary<int, int[]> { {23, new int[] { 35 } }, {26, new int[] { 200, 100 } }, {27, new int[] { 35 } }, {48, new int[] { 200, 100 } }, {53, new int[] { 35 } }, {59, new int[] { 200, 100 } }, {65, new int[] { 15 } }, {66, new int[] { 15 } }, {70, new int[] { 15 } }, {72, new int[] { 15 } }, {93, new int[] { 35 } }, {96, new int[] { 200, 100 } } } },
		{ 2, new Dictionary<int, int[]> { {65, new int[] { 15 } }, {66, new int[] { 15 } }, {68, new int[] { 15 } }, {69, new int[] { 15 } }, {116, new int[] { 200, 100 } }, {117, new int[] { 35 } }, {119, new int[] { 35 } }, {122, new int[] { 200, 100 } }, {125, new int[] { 200, 100 } }, {126, new int[] { 35 } }, {129, new int[] { 35 } }, {130, new int[] { 200, 100 } }, {373, new int[] { 15 } }, {377, new int[] { 35 } }, {381, new int[] { 200, 100 } } } },
		{ 3, new Dictionary<int, int[]> { {32, new int[] { 35 } }, {70, new int[] { 200, 100 } }, {71, new int[] { 35 } }, {73, new int[] { 15 } }, {75, new int[] { 15 } }, {84, new int[] { 15 } }, {96, new int[] { 200, 100 } }, {110, new int[] { 15 } }, {124, new int[] { 35 } }, {126, new int[] { 35 } }, {245, new int[] { 200, 100 } }, {314, new int[] { 0 } }, {342, new int[] { 15 } }, {347, new int[] { 35 } }, {350, new int[] { 200, 100 } }, {406, new int[] { 200, 100 } } } },
		{ 4, new Dictionary<int, int[]> { {86, new int[] { 15 } }, {87, new int[] { 15 } }, {89, new int[] { 15 } }, {122, new int[] { 15 } }, {238, new int[] { 200, 100 } }, {240, new int[] { 35 } }, {243, new int[] { 35 } }, {245, new int[] { 200, 100 } }, {247, new int[] { 35 } }, {249, new int[] { 200, 100 } }, {251, new int[] { 35 } }, {254, new int[] { 200, 100 } }, {300, new int[] { 0 } } } },
		{ 5, new Dictionary<int, int[]> { {93, new int[] { 15 } }, {94, new int[] { 15 } }, {95, new int[] { 15 } }, {99, new int[] { 15 } }, {165, new int[] { 200, 100 } }, {235, new int[] { 35 } }, {239, new int[] { 200, 100 } }, {242, new int[] { 35 } }, {245, new int[] { 200, 100 } }, {246, new int[] { 35 } }, {250, new int[] { 200, 100 } }, {251, new int[] { 35 } } } },
		{ 6, new Dictionary<int, int[]> { {56, new int[] { 15 } }, {58, new int[] { 15 } }, {67, new int[] { 35 } }, {68, new int[] { 200, 100 } }, {69, new int[] { 35 } }, {72, new int[] { 200, 100 } }, {98, new int[] { 15 } }, {117, new int[] { 15 } }, {118, new int[] { 35 } }, {121, new int[] { 200, 100 } }, {125, new int[] { 35 } }, {128, new int[] { 200, 100 } } } },
		{ 7, new Dictionary<int, int[]> { {65, new int[] { 15 } }, {114, new int[] { 15 } }, {115, new int[] { 15 } }, {116, new int[] { 15 } }, {223, new int[] { 35 } }, {226, new int[] { 200, 100 } }, {228, new int[] { 35 } }, {230, new int[] { 200, 100 } }, {235, new int[] { 35 } }, {238, new int[] { 200, 100 } }, {241, new int[] { 35 } }, {243, new int[] { 200, 100 } } } },
		{ 8, new Dictionary<int, int[]> { {50, new int[] { 15 } }, {51, new int[] { 15 } }, {53, new int[] { 35 } }, {57, new int[] { 200, 100 } }, {67, new int[] { 35 } }, {70, new int[] { 200, 100 } }, {83, new int[] { 15 } }, {107, new int[] { 15 } }, {126, new int[] { 15 } }, {134, new int[] { 35 } }, {136, new int[] { 200, 100 } }, {137, new int[] { 35 } }, {140, new int[] { 200, 100 } }, {141, new int[] { 35 } }, {144, new int[] { 200, 100 } } } },
		{ 9, new Dictionary<int, int[]> { {255, new int[] { 150, 100 } }, {256, new int[] { 15 } }, {257, new int[] { 5 } } } },
		{ 10, new Dictionary<int, int[]> { {262, new int[] { 150, 100 } }, {273, new int[] { 15 } }, {274, new int[] { 35 } } } },
		{ 11, new Dictionary<int, int[]> { {42, new int[] { 15 } }, {52, new int[] { 15 } }, {72, new int[] { 15 } }, {75, new int[] { 15 } }, {100, new int[] { 200, 100 } }, {103, new int[] { 35 } }, {104, new int[] { 200, 100 } }, {107, new int[] { 35 } }, {108, new int[] { 200, 100 } }, {111, new int[] { 35 } }, {112, new int[] { 200, 100 } }, {115, new int[] { 35 } }, {290, new int[] { 15 } }, {294, new int[] { 35 } }, {297, new int[] { 200, 100 } } } },
		{ 12, new Dictionary<int, int[]> { {43, new int[] { 15 } }, {87, new int[] { 15 } }, {98, new int[] { 35 } }, {101, new int[] { 200, 100 } }, {102, new int[] { 35 } }, {105, new int[] { 200, 100 } }, {120, new int[] { 15 } }, {143, new int[] { 15 } }, {149, new int[] { 35 } }, {152, new int[] { 200, 100 } }, {153, new int[] { 35 } }, {156, new int[] { 200, 100 } } } },
		{ 13, new Dictionary<int, int[]> { {25, new int[] { 15 } }, {55, new int[] { 15 } }, {59, new int[] { 35 } }, {62, new int[] { 200, 100 } }, {65, new int[] { 35 } }, {66, new int[] { 200, 100 } }, {68, new int[] { 15 } }, {102, new int[] { 15 } }, {107, new int[] { 35 } }, {110, new int[] { 200, 100 } }, {111, new int[] { 35 } }, {114, new int[] { 200, 100 } } } },
		{ 14, new Dictionary<int, int[]> { {34, new int[] { 15 } }, {50, new int[] { 15 } }, {65, new int[] { 15 } }, {83, new int[] { 15 } }, {90, new int[] { 35 } }, {93, new int[] { 200, 100 } }, {94, new int[] { 35 } }, {97, new int[] { 200, 100 } }, {98, new int[] { 35 } }, {101, new int[] { 200, 100 } }, {102, new int[] { 35 } }, {105, new int[] { 200, 100 } } } },
		{ 15, new Dictionary<int, int[]> { {10, new int[] { 35 } }, {17, new int[] { 200, 100 } }, {33, new int[] { 15 } }, {37, new int[] { 35 } }, {40, new int[] { 200, 100 } }, {49, new int[] { 15 } }, {71, new int[] { 15 } }, {75, new int[] { 35 } }, {78, new int[] { 200, 100 } }, {93, new int[] { 15 } }, {97, new int[] { 35 } }, {100, new int[] { 200, 100 } } } },
	};

	public static int DiscountFor(int job, int skill, int rank)
	{
		if (rank < 1 || !Tables.TryGetValue(job, out var map) || !map.TryGetValue(skill, out var amounts) || amounts.Length == 0) return 0;
		return amounts[Math.Min(rank - 1, amounts.Length - 1)];
	}

	public static int Cost(int job, int skill, SkillCatalog.Def def, int rank, bool questCompleted)
	{
		if (def == null) return 0;
		int cost = SkillCatalog.Cost(def, rank);
		if (def.UsesTp || !questCompleted) return cost;
		return Math.Max(0, cost - DiscountFor(job, skill, rank));
	}
}
