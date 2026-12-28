package character

import (
	"encoding/json"
	"fmt"
)

// SetExpertJob 写入转职任务授予的副职业号（1 附魔师 / 2 炼金术师 / 3 分解师 /
// 4 人偶师）。四条转职任务在源里互为 [collision quest]，一个角色只可能拿到其中
// 一个号；已持有不同号时拒绝写入 —— 那说明存档不是本服结算产出的，让整笔结算
// 回滚也比覆盖别人的副职业安全。
//
// 走 mergeSkillState（learning.go 里的通用"按字段覆盖回 raw"合并器）而不是整体
// 重序列化，是为了保住同一份 state JSON 里的背包、穿戴等未被 State 建模的键。
func SetExpertJob(raw json.RawMessage, profession uint32) (json.RawMessage, error) {
	if profession == 0 {
		return raw, nil
	}
	var st State
	if e := json.Unmarshal(raw, &st); e != nil {
		return nil, e
	}
	if st.ExpertJob != 0 && st.ExpertJob != profession {
		return nil, fmt.Errorf("character already holds expert job %d", st.ExpertJob)
	}
	st.ExpertJob = profession
	return mergeSkillState(raw, st)
}
