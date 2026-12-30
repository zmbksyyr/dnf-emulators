package dnfbridge

import (
	"strings"

	"longheng.io/server/internal/modules/dnf/pvf"
)

// currentAwakeningCouponCoversExternal 判定一张觉醒完成券是否同时覆盖外传职业
// （黑暗武士/缔造者）的「自觉/自我觉醒」任务。
//
// 判据只来自运行时 PVF `[action type]`：第一个整数是动作类别（一次觉醒 1、
// 二次觉醒 0），第二个整数 1 表示“含自我觉醒”覆盖。真档对照：
//   - 490008306 `[first awaken clear]  1 1`（一次觉醒和自觉任务）→ 覆盖
//   - 490008307 `[second awaken clear] 0 1`（二次觉醒和自觉任务）→ 覆盖
//   - 10157835 / 10157836 / 10159052 / 10303236 / 10303915 / 10303916 → 覆盖
//   - 10162928 / 10162929 / 10164042 / 10164650（外传角色无法使用）只有第一个
//     整数（`1` 或 `0`）→ 不覆盖
//   - 更老的券即使没有参数也不覆盖
//
// 券面文字里的「外传角色无法使用 / 外传职业无法使用」作为额外的 PVF 侧否决，
// 防止将来出现参数与文案矛盾的券被误放行。
func currentAwakeningCouponCoversExternal(doc *pvf.Document) bool {
	if doc == nil {
		return false
	}
	values := doc.Ints("action type")
	if len(values) < 2 || values[1] != 1 {
		return false
	}
	for _, text := range append(doc.Texts("name"), doc.Texts("explain")...) {
		if strings.Contains(text, "外传角色无法使用") || strings.Contains(text, "外传职业无法使用") {
			return false
		}
	}
	return true
}
