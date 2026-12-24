// [115US-NEW:ispins] 二开新增（上游基线无此文件）
package main

import (
	"crypto/rand"
	"dfolan/internal/legion"
	"fmt"
	"math/big"
)

// 伊斯大陆每局图序（four-stage permutation）。来源：参考更新包 R7
// cmd/wireprobe/ispins_order.go（2026-10-18 合并，见 merge-records）。
// 官服 UI 支持玩家换序；单机线此前固定默认序，现改为每局随机排列且
// 不与上一局重复。dungeon 索引本身仍是 COS 里的 dungeon_info_data 位置。

// newIspinsOrder 洗牌出 0..3 的排列；hasPrevious 时要求与上一局不同。
// Four entries are a native wire bound; their dungeon IDs remain in the COS.
func newIspinsOrder(previous [4]byte, hasPrevious bool) ([4]byte, error) {
	for {
		order := [4]byte{0, 1, 2, 3}
		for i := len(order) - 1; i > 0; i-- {
			n, err := rand.Int(rand.Reader, big.NewInt(int64(i+1)))
			if err != nil {
				return [4]byte{}, fmt.Errorf("Ispins order entropy: %w", err)
			}
			j := int(n.Int64())
			order[i], order[j] = order[j], order[i]
		}
		if !hasPrevious || order != previous {
			return order, nil
		}
	}
}

// dungeonIndex 返回阶段 phase 的 dungeon_info_data 源索引。未持有图序的
// 会话（诊断向量/历史会话）回放官服默认序。
func (r *ispinsRun) dungeonIndex(phase int) byte {
	if r.orderOwned {
		return r.order[phase]
	}
	return legion.IspinsStageDungeonIndex[phase]
}

// captureStage 返回阶段 phase 在官服捕获序（辅助帧表排布）中的位次。
func (r *ispinsRun) captureStage(phase int) int {
	index := r.dungeonIndex(phase)
	for i, captured := range legion.IspinsStageDungeonIndex {
		if index == captured {
			return i
		}
	}
	panic("invalid owned Ispins dungeon index")
}
