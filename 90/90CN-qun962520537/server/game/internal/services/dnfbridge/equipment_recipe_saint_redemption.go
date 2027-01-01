package dnfbridge

import (
	"fmt"
	"strings"

	dnfpvf "longheng.io/server/internal/modules/dnf/pvf"
)

type currentSaintRedemptionShape struct {
	input, output int64
	keepSockets   bool
}

// Unique drawings in selector 10304384 of the current 90 PVF. The final six
// weapons do not have [maintain socket stat]. Follow the per-drawing contract.
var currentSaintRedemptionUpgradeShapes = map[int64]currentSaintRedemptionShape{
	10159666: {109040091, 109040315, true},  // 圣耀救赎苦无
	10159667: {101000497, 101000728, true},  // 圣耀救赎短剑
	10159668: {101010653, 101010864, true},  // 圣耀救赎太刀
	10159669: {101020459, 101020674, true},  // 圣耀救赎钝器
	10159670: {101030517, 101030741, true},  // 圣耀救赎巨剑
	10159671: {101040332, 101040493, true},  // 圣耀救赎光剑
	10159672: {102000327, 102000514, true},  // 圣耀救赎手套
	10159673: {102010392, 102010577, true},  // 圣耀救赎臂铠
	10159674: {102020300, 102020483, true},  // 圣耀救赎利爪
	10159675: {102030331, 102030485, true},  // 圣耀救赎拳套
	10159676: {102040364, 102040548, true},  // 圣耀救赎东方棍
	10159677: {104000341, 104000549, true},  // 圣耀救赎左轮枪
	10159678: {104010322, 104010535, true},  // 圣耀救赎自动手枪
	10159679: {104020323, 104020533, true},  // 圣耀救赎步枪
	10159680: {104030327, 104030537, true},  // 圣耀救赎手炮
	10159681: {104040343, 104040553, true},  // 圣耀救赎手弩
	10159682: {106000279, 106000500, true},  // 圣耀救赎战矛
	10159683: {106010307, 106010528, true},  // 圣耀救赎棍棒
	10159684: {106020368, 106020573, true},  // 圣耀救赎魔杖
	10159685: {106030403, 106030605, true},  // 圣耀救赎法杖
	10159686: {106040284, 106040472, true},  // 圣耀救赎扫把
	10159687: {108000315, 108000466, true},  // 圣耀救赎十字架
	10159688: {108010285, 108010436, true},  // 圣耀救赎念珠
	10159689: {108020261, 108020420, true},  // 圣耀救赎图腾
	10159690: {108030320, 108030470, true},  // 圣耀救赎镰刀
	10159691: {108040275, 108040424, true},  // 圣耀救赎战斧
	10159692: {109000262, 109000482, true},  // 圣耀救赎匕首
	10159693: {109010251, 109010440, true},  // 圣耀救赎双剑
	10159694: {109030148, 109030332, true},  // 圣耀救赎手杖
	10159695: {114000096, 114000237, true},  // 圣耀救赎长枪
	10159696: {114010082, 114010216, true},  // 圣耀救赎战戟
	10300927: {114020120, 114020122, false}, // 圣耀救赎光枪
	10300928: {114030113, 114030116, false}, // 圣耀救赎暗矛
	10303385: {116010122, 116010125, false}, // 圣耀救赎小太刀
	10303405: {116020121, 116020122, false}, // 圣耀救赎重剑
	10303659: {116000144, 116000145, false}, // 圣耀救赎长刀
	10303731: {116030150, 116030152, false}, // 圣耀救赎源力剑
}

// The selection box costs 10 refined terranium. Its drawings declare their own
// exchange field of 25. An owned drawing uses only the [input item] vector for
// op25, including exactly 40 refined terranium. Validate both the catalog and
// the source before treating the exchange field as separate from crafting.
func currentSaintRedemptionOwnedUpgradeShopPrice(entry equipmentRecipeEntry, document *dnfpvf.Document) (bool, error) {
	shape, known := currentSaintRedemptionUpgradeShapes[entry.ItemID]
	return validateOwnedDrawingPrice(entry, document, "saint_redemption", known && !entry.MinimumItemmakingFound, shape.keepSockets, shape.output, equipmentRecipeItemStack{10158964, 25}, []equipmentRecipeItemStack{{shape.input, 1}, {10158964, 40}, {10159623, 128}, {10157918, 50}})
}

// Check the unmodified source and the catalog independently. Only the exact
// purchase vector may be removed from an already-owned drawing's recipe.
func validateOwnedDrawingPrice(entry equipmentRecipeEntry, document *dnfpvf.Document, family string, validShape, keepSockets bool, output int64, price equipmentRecipeItemStack, materials []equipmentRecipeItemStack) (bool, error) {
	reject := func() (bool, error) {
		return false, fmt.Errorf("%w: %s_shape_invalid", errCurrentEquipmentRecipeCompoundUnsupported, family)
	}

	if !validShape || document == nil || entry.Kind != equipmentRecipeKindMaterialOutput || entry.MaintainAbility != "normal" ||
		entry.MaintainSocketStat != keepSockets || entry.GoldCostFound || entry.GoldCost != 0 ||
		len(entry.ZeroCountPairs) != 0 || len(entry.FailOutputs) != 0 || entry.SuccessRateFound || entry.CreationRateFound {
		return reject()
	}
	for _, section := range document.Sections {
		if strings.EqualFold(strings.TrimPrefix(strings.TrimSpace(section.Name), "/"), "usable datetime") {
			return reject()
		}
	}
	for _, field := range []struct {
		name      string
		got, want []equipmentRecipeItemStack
	}{
		{"need material", entry.ExtraMaterials, []equipmentRecipeItemStack{price}},
		{"input item", entry.Materials, materials},
		{"output item", entry.Outputs, []equipmentRecipeItemStack{{output, 1}}},
	} {
		if !equalEquipmentRecipeStacks(field.got, field.want) {
			return reject()
		}
		// The shared qualification check rejects duplicates and misplaced or
		// nonempty closers. These three PVF vectors also require the closer.
		tokens, found, err := currentEquipmentRecipeCompoundQualificationTokens(document, field.name)
		if err != nil || !found || len(tokens) != 2*len(field.want) {
			return reject()
		}
		if _, closed := document.Section("/" + field.name); !closed {
			return reject()
		}
		for i, pair := range field.want {
			id, count := tokens[2*i], tokens[2*i+1]
			if id.Kind != dnfpvf.TokenInt || count.Kind != dnfpvf.TokenInt || id.Int != pair.ItemID || count.Int != pair.Count {
				return reject()
			}
		}
	}
	return true, nil
}
