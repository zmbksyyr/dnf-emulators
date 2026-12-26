package catalog

// StackableSlotRange 给出可堆叠物品该放哪一段背包格位。
//
// 它是**唯一**的一份分页规则:导入期(直掉物能不能入库)与运行期(奖励/拾取
// 落哪一格)都读这里,不许各自漂移——两边只要有一处不一致,客户端就会看到
// "该格不允许此物品"并整体拒绝背包。
//
// 三条依据,按强度排列:
//
//  1. 客户端实测(2026-09-16):`[material]` 只能进 121-176、`[waste]` 只能进 65-120;
//     把 `[material]` 放进 65-120 这类错页状态,客户端判"该格不允许此物品"并直接
//     拒掉拖动。
//  2. 参考实现的默认页:`reference/ServerS4A21` 的 `ItemMetadataResolver.GetSlotRange`
//     (只参考思路,没有搬代码)除装备与 `[flag gem]`/`[material expert job]`/
//     `[avatar emblem]`/`[material]`/`[quest]` 之外的可堆叠物品**一律落 65-120**。
//     它的两个已取证条目与我们实测完全吻合(`[material]`→121-176、默认→65-120),
//     所以未取证的种类按同一个默认落 65-120,而不是整次拒绝——当前 PVF 里 4092 个
//     带 `[booster info]` 的箱子有 885 个因此连开都开不了(见 docs/BUG清单.md)。
//  3. v105从当前55 EXE独立确认[quest]类型8与177-232页范围，见分支地址。
//  4. 新端V5辅助参考 Cn115StackableSlots.cs 明确把[material expert job]
//     分到独立页233-288（ExpertMaterialFirst/Last），与普通材料121-176、
//     任务177-232、徽章289起分离。任务10333149等expert job材料奖励按此页
//     入库；来源是V5辅助参考，不是旧55端实测。其余未取证特殊类型继续拒绝。
func StackableSlotRange(kind string) (uint16, uint16, bool) {
	switch kind {
	case "[material]":
		return 121, 176, true
	case "[quest]":
		// Exact55: parser1474dd673 stores type8 at definition+814;
		// 14625aef4..14625afa6 routes type8 to page start0xb1;
		// 145f5a8fa..145f5a913 ends that page before0xe9.
		return 177, 232, true
	case "[material expert job]":
		// Source: V5 Cn115StackableSlots.Range, ExpertMaterialFirst/Last.
		return 233, 288, true
	case "[flag gem]", "[avatar emblem]":
		return 0, 0, false
	}
	return 65, 120, true
}
