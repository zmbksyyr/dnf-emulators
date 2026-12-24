// [115US-NEW:wire-id] 二开新增（上游基线无此文件）
package main

import "testing"

// 运行期 actor id 分配器的行为门禁（方案 B）：
// 分配带固定在 1..32767（机器人段 0x8000+ 永不触碰），同一连接复用同一个 id，
// 已被在用的 id 必须跳过——这三条任一失守，多账号同场景就会回到互相顶替。
func TestRuntimeActorAllocationSkipsTaken(t *testing.T) {
	h := newLanHub()
	// 占住一小段低位 id，模拟其他在线连接/机器人。
	for _, taken := range []uint16{1, 2, 3} {
		h.add(&lanPeer{roleID: int64(taken), actorID: taken, info: []byte{0, 1, 0, 3, 86}})
	}
	seen := map[uint16]bool{}
	for i := 0; i < 50; i++ {
		id := allocateRuntimeActorID(h)
		if id < runtimeActorMin || id > runtimeActorMax {
			t.Fatalf("id %d 越出分配带 [%d,%d]", id, runtimeActorMin, runtimeActorMax)
		}
		if id >= 0x8000 {
			t.Fatalf("id %d 撞上机器人段", id)
		}
		if h.actorTaken(id) {
			t.Fatalf("id %d 被重复分配", id)
		}
		if seen[id] {
			t.Fatalf("id %d 在同一轮里出现两次", id)
		}
		seen[id] = true
		h.add(&lanPeer{roleID: int64(id), actorID: id, info: []byte{0, 1, 0, 3, 86}})
	}
}

func TestRuntimeActorConnectionReuse(t *testing.T) {
	h := newLanHub()
	client := &gameConnection{gatewayRuntime: &gatewayRuntime{}}
	client.hub = h
	first := client.runtimeActorID()
	if first == 0 {
		t.Fatal("首次分配返回 0")
	}
	if again := client.runtimeActorID(); again != first {
		t.Errorf("同一连接复用失败：first=%d again=%d", first, again)
	}
	other := &gameConnection{gatewayRuntime: &gatewayRuntime{}}
	other.hub = h
	h.add(&lanPeer{roleID: 1, actorID: first, info: []byte{0, 1, 0, 3, 86}})
	if second := other.runtimeActorID(); second == first {
		t.Errorf("两个连接分到同一个 id %d：同场景必互串", second)
	}
}
