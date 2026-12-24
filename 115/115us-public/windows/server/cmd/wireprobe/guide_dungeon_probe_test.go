package main

import "testing"

// 取证探针开关只允许影响被点名的频道类型：不设环境变量时红门直进副本必须逐条等于
// [guide dungeon index] 的直读值，设了也只改那一条 —— 红门是实机跑通的通用进场链路，
// 探针不能把它变成第二套规则。
func TestGuideDungeonProbe(t *testing.T) {
	directory := func() map[uint32]uint32 {
		return map[uint32]uint32{101: 100004137, 102: 100004131, 103: 100004134}
	}

	t.Setenv("DFO_GUIDE_DUNGEON_OVERRIDE", "")
	if got := guideDungeonProbe(directory()); len(got) != 3 || got[103] != 100004134 {
		t.Fatalf("未设置探针时红门目标被改动：%+v", got)
	}

	t.Setenv("DFO_GUIDE_DUNGEON_OVERRIDE", "103=400001963")
	got := guideDungeonProbe(directory())
	if got[103] != 400001963 || got[101] != 100004137 || got[102] != 100004131 || len(got) != 3 {
		t.Fatalf("探针只应改频道类型 103，得到 %+v", got)
	}

	// 非法项必须整条忽略，不能把红门改成 0（那等于给该频道关掉进场）。
	t.Setenv("DFO_GUIDE_DUNGEON_OVERRIDE", "103=abc,=400001963,7=0")
	if got := guideDungeonProbe(directory()); got[103] != 100004134 || len(got) != 3 {
		t.Fatalf("非法项被接受，得到 %+v", got)
	}
}
