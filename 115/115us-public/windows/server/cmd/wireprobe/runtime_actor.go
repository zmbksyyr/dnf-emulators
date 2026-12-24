// [115US-NEW:wire-id] 二开新增（上游基线无此文件）
package main

import "sync/atomic"

// 运行期场景 actor id（方案 B，2026-10-21）。
//
// 背景：数据库 characters.wire_id 是客户端选角界面的小整数槽位索引（按账号
// 1..k 分配），跨账号全局化会让选角界面越界闪退（2026-10-21 实机事故：
// 0041 迁移上线后三个账号实测崩溃，已回滚）。但场景广播（lan_hub）与在线目录
// 都按 actor id 编址，多账号同处一个场景（城镇、奥德赛/赛季共享频道）时同号
// 角色互相顶替——A 的角色突然变成 B 的。
//
// 解法：连接进世界时在内存里把 role.WireID 覆盖为运行期分配的连接级唯一 id，
// 数据库完全不碰。机器人早就是同一先例（town_robot_management.go 里
// role.WireID = b.peer.actorID），选角界面走的 CharacterRow.Slot 是名单下标，
// 与此无关。
//
// 分配带 1..32767（0x7FFF）：避开机器人/假人的 0x8000+ 段；0 保留为未分配。
// 单调递增加回绕，分配时用 hub.actorTaken 跳过在用的 id；连接断开时 peer 已由
// defer departArea 从 hub 注销，所以不需要显式归还，回绕复用天然安全。
var runtimeActorSeq uint32

const (
	runtimeActorMin = 1
	runtimeActorMax = 32767 // 0x7FFF，机器人段从 0x8000 起（lan_actor.go）
)

// allocateRuntimeActorID 取一个当前 hub 里没人用的运行期 actor id。
func allocateRuntimeActorID(h *lanHub) uint16 {
	for i := 0; i < runtimeActorMax; i++ {
		n := atomic.AddUint32(&runtimeActorSeq, 1)
		id := uint16(n%runtimeActorMax) + runtimeActorMin
		if h == nil || !h.actorTaken(id) {
			return id
		}
	}
	// 32767 个 id 全部被在：单机/私服规模不可达，退回最小值也不阻断进世界。
	return runtimeActorMin
}

// runtimeActorID 返回本连接的运行期 actor id；首次调用时分配，之后整个连接
// 生命周期复用（返回选角再进世界不换新号，避免旧 peer 残留期撞号）。
func (client *gameConnection) runtimeActorID() uint16 {
	if client.runtimeActor == 0 {
		client.runtimeActor = allocateRuntimeActorID(client.hub)
	}
	return client.runtimeActor
}
