package dnfbridge

// assistSameSlots 比较两个槽位列表是否完全一致（两者都按槽位升序，长度相同且逐项相同）。
// 用途：disjoint commit 提交前复核快照（预览后被卖掉/移走 → 视为 stale）。
func assistSameSlots(a, b []int16) bool {
	if len(a) != len(b) {
		return false
	}
	for index := range a {
		if a[index] != b[index] {
			return false
		}
	}
	return true
}
