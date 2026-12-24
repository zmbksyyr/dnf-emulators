// [115US-NEW:fatigue] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"encoding/json"
	"testing"
	"time"

	"dfolan/internal/character"
	"dfolan/internal/localgm"
)

// /fatigue-free 热切换：5051 活动管理保存免疲劳后经 localgm 桥即时下发，
// 网关进程不重启即对后续进本/房间记费生效；开关可逆；空 Body 为查询。
func TestFatigueFreeHotSwitch(t *testing.T) {
	svc := &character.FatigueService{
		Rules:    character.FatigueRules{DailyLimit: 156, RoomCost: 1},
		Location: time.UTC,
	}
	g := &onlineGMRegistry{fatigue: svc}
	const dungeon = 100005014
	if got := svc.EnterCostFor(dungeon); got != 1 {
		t.Fatalf("baseline EnterCostFor=%d, want 1", got)
	}
	body, _ := json.Marshal(map[string]bool{"free": true})
	res := g.execute(context.Background(), localgm.Request{Path: "/fatigue-free", Body: body})
	if res.Status != 200 {
		t.Fatalf("set status=%d body=%s", res.Status, res.Body)
	}
	if got := svc.EnterCostFor(dungeon); got != 0 {
		t.Fatalf("after hot switch EnterCostFor=%d, want 0", got)
	}
	// 空 Body = 查询当前状态
	q := g.execute(context.Background(), localgm.Request{Path: "/fatigue-free"})
	var state struct {
		Free    bool   `json:"free"`
		Service string `json:"service"`
	}
	if err := json.Unmarshal(q.Body, &state); err != nil || !state.Free || state.Service != "loaded" {
		t.Fatalf("query state=%+v err=%v", state, err)
	}
	// 关回去，确认可逆
	off, _ := json.Marshal(map[string]bool{"free": false})
	res = g.execute(context.Background(), localgm.Request{Path: "/fatigue-free", Body: off})
	if res.Status != 200 {
		t.Fatalf("unset status=%d body=%s", res.Status, res.Body)
	}
	if got := svc.EnterCostFor(dungeon); got != 1 {
		t.Fatalf("after disable EnterCostFor=%d, want 1", got)
	}
}

// 疲劳体系未启用（fatigue 为 nil）时本就不扣疲劳，热切换路径要回报 free=true
// 而不是报错，避免 5051 误判下发失败。
func TestFatigueFreeHotSwitchServiceDisabled(t *testing.T) {
	g := &onlineGMRegistry{}
	body, _ := json.Marshal(map[string]bool{"free": true})
	res := g.execute(context.Background(), localgm.Request{Path: "/fatigue-free", Body: body})
	if res.Status != 200 {
		t.Fatalf("status=%d body=%s", res.Status, res.Body)
	}
	var state struct {
		Free    bool   `json:"free"`
		Service string `json:"service"`
	}
	if err := json.Unmarshal(res.Body, &state); err != nil || !state.Free || state.Service != "disabled" {
		t.Fatalf("state=%+v err=%v", state, err)
	}
}
