package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"fmt"
)

// NextClearMapDungeon 返回“开始下个任务”(结果窗 CMD72 {1,1,1})应进入的剧情副本。
//
// 当前客户端(55.9.19.0)在结果窗点“开始下个任务”时由 146e620d0(win,3,1) 先经
// 1449f50a0 发 CMD72 {mode 1, action 1, 1},再发 {1,3,1};应答处理器 146e64e60 对
// action 1 只显示“稍后将移动到下一个地下城”并等待,之后不再发 CMD16(v70 实测
// runtime/diagnostic-v70-20260916-011117 events 1235-1254:两条 CMD72 后只剩心跳)。
// 客户端本地路线 1449f6aa0 从已接受任务中取第一张目标地图;服务端按同一来源
// (当前 PVF 任务表 + 任务副本表)独立选择:已接受、尚未记账通关(remaining>0)
// 的 `[clear map]` 任务,任务副本表中 QuestID 一致、目标地图属于该副本、等级
// 达标;多个候选取任务 ID 最小者。current仅供调用方记录；不能排除整个
// 副本ID，因为连续任务可复用同一副本的不同任务迷宫。
// 不写死任何任务/副本 ID。
func (s *Session) NextClearMapDungeon(current uint32) (catalog.Dungeon, error) {
	if s.Store == nil || s.Catalog == nil || s.Dungeons == nil {
		return catalog.Dungeon{}, fmt.Errorf("next quest dungeon owner unavailable")
	}
	qs, e := s.Store.Quests(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
	if e != nil {
		return catalog.Dungeon{}, e
	}
	var chosen *catalog.Dungeon
	for _, q := range qs {
		if q.Status != "accepted" || q.Remaining == 0 {
			continue
		}
		d := s.Catalog.Quests[uint32(q.ID)]
		if d.Kind != "[clear map]" || !objective(d) {
			continue
		}
		target := uint32(d.ObjectiveCells[0].Value)
		for _, m := range s.Dungeons.Dungeons {
			if m.QuestID != q.ID || uint32(s.Role.Level) < m.MinimumLevel {
				continue
			}
			owns := false
			for _, r := range m.Rooms {
				for _, layer := range r.LayerRooms {
					if layer.ID == target {
						owns = true
					}
				}
				if r.ID == target {
					owns = true
					break
				}
			}
			if !owns {
				continue
			}
			if chosen == nil || m.QuestID < chosen.QuestID {
				copy := m
				chosen = &copy
			}
		}
	}
	if chosen == nil {
		return catalog.Dungeon{}, fmt.Errorf("no accepted clear-map quest with a source maze remains")
	}
	return *chosen, nil
}
