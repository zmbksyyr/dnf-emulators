package dnfbridge

import dnfpvf "longheng.io/server/internal/modules/dnf/pvf"

// These drawings reuse [need material] for the exchange price. Crafting an
// owned drawing consumes only its checked [input item] vector. Socket retention
// differs between medals and Cosmos. No other recipes inherit the exception.
type currentRaidAccessoryShape struct {
	input, output int64
	slot          string
}

var currentRaidMedals = map[int64]currentRaidAccessoryShape{
	10095691: {100300210, 100300214, "amulet"}, // 安徒恩的征伐勋章 - 项链
	10095692: {100312093, 100312097, "wrist"},  // 安徒恩的征伐勋章 - 手镯
	10095693: {100321948, 100321956, "ring"},   // 安徒恩的征伐勋章 - 戒指
	10095694: {100300211, 100300215, "amulet"}, // 天界守护者的勋章 - 项链
	10095695: {100312094, 100312098, "wrist"},  // 天界守护者的勋章 - 手镯
	10095696: {100321949, 100321957, "ring"},   // 天界守护者的勋章 - 戒指
}
var currentRaidCosmos = map[int64]currentRaidAccessoryShape{
	// 黑洞湮灭 项链（引力 : 万物之拥 400300070）
	490007857: {100300733, 400300070, "amulet"}, // 氤氲之息
	490007858: {100300221, 400300070, "amulet"}, // 无尽贪食之影
	490007859: {100300732, 400300070, "amulet"}, // 天空的里程碑 - 阁道三
	// 白洞创生 项链（银河远航之帆 400300071）
	490007860: {100300733, 400300071, "amulet"}, // 氤氲之息
	490007861: {100300221, 400300071, "amulet"}, // 无尽贪食之影
	490007862: {100300732, 400300071, "amulet"}, // 天空的里程碑 - 阁道三
	// 黑洞湮灭 手镯（光 : 无垠之昼 400310070）
	490007863: {100312425, 400310070, "wrist"}, // 启明星的指引
	490007864: {100312103, 400310070, "wrist"}, // 无尽贪食之力
	490007865: {100312424, 400310070, "wrist"}, // 天空的灯塔 - 王良四
	// 白洞创生 手镯（北境星云 400310071）
	490007866: {100312425, 400310071, "wrist"}, // 启明星的指引
	490007867: {100312103, 400310071, "wrist"}, // 无尽贪食之力
	490007868: {100312424, 400310071, "wrist"}, // 天空的灯塔 - 王良四
	// 黑洞湮灭 戒指（暗 : 无限之夜 400320074）
	490007869: {100322294, 400320074, "ring"}, // 清泉流响
	490007870: {100321962, 400320074, "ring"}, // 无尽贪食之殇
	490007871: {100322293, 400320074, "ring"}, // 天空的引路人 - 王良一
	// 白洞创生 戒指（不息之风 400320075）
	490007872: {100322294, 400320075, "ring"}, // 清泉流响
	490007873: {100321962, 400320075, "ring"}, // 无尽贪食之殇
	490007874: {100322293, 400320075, "ring"}, // 天空的引路人 - 王良一
}

func currentRaidAccessoryShopPrice(entry equipmentRecipeEntry, document *dnfpvf.Document, shape currentRaidAccessoryShape, cosmos bool) (bool, error) {
	valid := entry.MinimumItemmakingFound && entry.MinimumItemmakingLevel == 8 && entry.MinimumItemmakingField == shape.slot
	if cosmos {
		return validateOwnedDrawingPrice(entry, document, "cosmos_accessory", valid, true, shape.output, equipmentRecipeItemStack{490007850, 48}, []equipmentRecipeItemStack{{shape.input, 1}, {10000224, 3}, {3262, 500}, {10158124, 14}, {10158964, 20}})
	}
	return validateOwnedDrawingPrice(entry, document, "anton_medal", valid, false, shape.output, equipmentRecipeItemStack{10093971, 175}, []equipmentRecipeItemStack{{shape.input, 1}, {10093972, 210}, {3160, 500}, {3167, 500}, {10000224, 1}})
}
