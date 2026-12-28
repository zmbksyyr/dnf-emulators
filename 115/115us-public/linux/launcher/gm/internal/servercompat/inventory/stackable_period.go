package inventory

import (
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"dfolauncher/gm/internal/servercompat/game/protocol"
	"encoding/json"
	"fmt"
	"os"
	"time"
)

// 启动时装载当前 PVF 的相对期限；不把固定日期或契约效果时长混入此表。
var stackablePeriods map[uint32]uint32

func (item BagItem) Row() [protocol.CurrentItemRecordSize]byte {
	return protocol.OrdinaryItem(item.Slot, item.Template, item.Amount, stackableRowPeriod(item.Template, item.ExpireTime))
}

func LoadStackablePeriods(path string) error {
	raw, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		return nil
	}
	if err != nil {
		return err
	}
	var source struct {
		Version int               `json:"version"`
		Items   map[uint32]uint32 `json:"items"`
	}
	if err := json.Unmarshal(raw, &source); err != nil {
		return err
	}
	if source.Version != 1 {
		return fmt.Errorf("物品相对期限目录版本无效")
	}
	for template, seconds := range source.Items {
		if template < 2 || seconds == 0 || seconds > 2147483647 {
			return fmt.Errorf("物品 %d 的相对期限无效", template)
		}
	}
	stackablePeriods = source.Items
	return nil
}

// 旧零值补源期限；新发放保存绝对到期时间，发送时投影剩余秒数。
// 仅处理目录明确声明相对期限的堆叠物，保留原有哨兵和旧相对秒数。
func stackableRowPeriod(template, stored uint32) uint32 {
	period := stackablePeriods[template]
	if period == 0 || stored == 2147483647 {
		return stored
	}
	if stored == 0 {
		return period
	}
	if stored < 946684800 {
		return stored
	}
	remaining := int64(stored) - time.Now().Unix()
	if remaining <= 0 {
		return 0
	}
	return uint32(remaining)
}

func stackableAwardExpiry(template uint32) uint32 {
	if seconds := stackablePeriods[template]; seconds > 0 {
		return uint32(time.Now().Unix() + int64(seconds))
	}
	return 0
}

// 发放期限取当前脚本的正整数天数，与服务端保持一致。
func ImportStackablePeriods(a *pvf.Archive, idx *catalog.ItemIndex) error {
	if idx.Source.Checksum != a.Snapshot().Checksum {
		return fmt.Errorf("物品期限与当前 PVF 不同源")
	}
	periods := map[uint32]uint32{}
	for _, id := range idx.StackableIDs() {
		if seconds := idx.StackablePeriod(id); seconds > 0 {
			periods[id] = seconds
		}
	}
	stackablePeriods = periods
	return nil
}
