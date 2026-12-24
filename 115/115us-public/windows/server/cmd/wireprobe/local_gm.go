package main

import (
	"context"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/localgm"
	"dfolan/internal/toolcmd/setlevel"
	"encoding/json"
	"fmt"
	// >>> [115US-MOD:online-count] 在线人数统计
	"log"
	// <<< [115US-MOD:online-count]
	"math"
	"path/filepath"
	// >>> [115US-MOD:online-count] 在线人数统计
	"sort"
	// <<< [115US-MOD:online-count]
	"strings"
	"sync"
	"time"
)

type onlineGMCall struct {
	ctx      context.Context
	request  localgm.Request
	response chan onlineGMResponse
}
type onlineGMResponse struct {
	matched bool
	result  localgm.Result
}
type onlineGMRegistry struct {
	mu       sync.Mutex
	clients  map[*gameConnection]bool
	database string
	// >>> [115US-MOD:online-count] 在线人数统计
	// fatigue 是进程级疲劳服务（bootstrap 装配，可能为 nil = 未启用疲劳体系）。
	// /fatigue-free 热切换直接写它的原子开关，与 /online-count 同属不路由到
	// 游戏连接的轻量进程级操作。
	fatigue *character.FatigueService
	// <<< [115US-MOD:online-count]
}

func (g *onlineGMRegistry) add(c *gameConnection) func() {
	g.mu.Lock()
	if g.clients == nil {
		g.clients = map[*gameConnection]bool{}
	}
	g.clients[c] = true
	g.mu.Unlock()
	return func() { g.mu.Lock(); delete(g.clients, c); g.mu.Unlock() }
}
func (g *onlineGMRegistry) execute(ctx context.Context, req localgm.Request) localgm.Result {
	// >>> [115US-MOD:online-count] 在线人数统计
	// /online-count 是轻量统计请求，不路由到任何游戏连接：直接回报当前在线
	// 连接数。gmtool 的登录器 info 接口（/api/launcher）经此拿"当前总在线数"。
	if req.Path == "/online-count" {
		g.mu.Lock()
		n := len(g.clients)
		g.mu.Unlock()
		return localgm.JSON(200, map[string]any{"ok": true, "online_count": n})
	}
	// /online-list 是 5051 在线角色监控请求：向每条连接广播状态采集，由各连接
	// 自己的主循环快照（worldSession 只能被自身协程触碰），注册表聚合后一次返回。
	if req.Path == "/online-list" {
		return g.onlineList(ctx)
	}
	// /fatigue-free 是 5051 活动管理的免疲劳热切换：保存后即时下发，网关不重启
	// 生效。持久化仍以 activity-settings.json / pvf-default.json 为准，本开关只
	// 覆盖当前进程运行期，重启后按原配置链恢复。
	if req.Path == "/fatigue-free" {
		return g.fatigueFreeSwitch(req)
	}
	if req.Path == "/dungeon-ticket-free" {
		return dungeonTicketSwitch(req)
	}
	// <<< [115US-MOD:online-count]
	ctx, cancel := context.WithTimeout(ctx, 60*time.Second)
	defer cancel()
	g.mu.Lock()
	cs := make([]*gameConnection, 0, len(g.clients))
	for c := range g.clients {
		cs = append(cs, c)
	}
	g.mu.Unlock()
	for _, c := range cs {
		call := onlineGMCall{ctx, req, make(chan onlineGMResponse, 1)}
		select {
		case c.gmCalls <- call:
		case <-c.connection.done:
			continue
		case <-ctx.Done():
			return localgm.Failure(504, ctx.Err())
		}
		select {
		case reply := <-call.response:
			if reply.matched {
				return reply.result
			}
		case <-c.connection.done:
			return localgm.Failure(409, fmt.Errorf("角色连接已断开；请刷新后以相同操作编号重试"))
		case <-ctx.Done():
			return localgm.Failure(504, fmt.Errorf("操作结果待确认；请以相同操作编号重试"))
		}
	}
	return localgm.Failure(409, fmt.Errorf("请先在游戏中进入选中的角色，再执行在线GM操作"))
	// >>> [115US-MOD:fatigue] 疲劳度
}

// fatigueFreeSwitch 是 /fatigue-free 的处理：Body 带 {"free":true|false} 时翻转
// 进程级免疲劳开关（原子写，与副本房间协程的读取并发安全）；Body 为空时只查询
// 当前状态。疲劳体系未启用（fatigue 为 nil）时本就不扣疲劳，直接回报 free=true。
func (g *onlineGMRegistry) fatigueFreeSwitch(req localgm.Request) localgm.Result {
	if g.fatigue == nil {
		return localgm.JSON(200, map[string]any{"ok": true, "free": true, "service": "disabled"})
	}
	var body struct {
		Free *bool `json:"free"`
	}
	if len(req.Body) > 0 {
		if err := json.Unmarshal(req.Body, &body); err != nil {
			return localgm.Failure(400, err)
		}
	}
	if body.Free != nil {
		g.fatigue.Free.Store(*body.Free)
		log.Printf("fatigue-free hot switch: free=%v（5051 活动管理即时下发；重启后按配置链恢复）", *body.Free)
	}
	return localgm.JSON(200, map[string]any{"ok": true, "free": g.fatigue.Free.Load(), "service": "loaded"})
}

// onlineStatusTimeout 是 /online-list 等待单条连接回执的上限：连接主循环正常情况下
// 立即受理 gmCalls，超时只出现在连接正卡在长阻塞操作里，届时跳过该连接不拖垮整次采集。
const onlineStatusTimeout = 3 * time.Second

// onlineList 广播 "/online-status" 到每条游戏连接并聚合在game中的角色快照。
// 未进角色（选角界面）的连接回报 in_game=false，只计入 connections 不进 players。
func (g *onlineGMRegistry) onlineList(ctx context.Context) localgm.Result {
	g.mu.Lock()
	cs := make([]*gameConnection, 0, len(g.clients))
	for c := range g.clients {
		cs = append(cs, c)
	}
	g.mu.Unlock()
	var mu sync.Mutex
	players := make([]map[string]any, 0, len(cs))
	var wg sync.WaitGroup
	for _, c := range cs {
		wg.Add(1)
		go func(c *gameConnection) {
			defer wg.Done()
			timer := time.NewTimer(onlineStatusTimeout)
			defer timer.Stop()
			call := onlineGMCall{ctx, localgm.Request{Path: "/online-status"}, make(chan onlineGMResponse, 1)}
			select {
			case c.gmCalls <- call:
			case <-c.connection.done:
				return
			case <-timer.C:
				return
			case <-ctx.Done():
				return
			}
			select {
			case reply := <-call.response:
				if !reply.matched {
					return
				}
				var m map[string]any
				if json.Unmarshal(reply.result.Body, &m) != nil {
					return
				}
				if inGame, _ := m["in_game"].(bool); !inGame {
					return
				}
				mu.Lock()
				players = append(players, m)
				mu.Unlock()
			case <-c.connection.done:
			case <-timer.C:
			case <-ctx.Done():
			}
		}(c)
	}
	wg.Wait()
	// 稳定排序：先频道后角色名，保证 5051 页面每次刷新顺序不跳。
	sort.Slice(players, func(i, j int) bool {
		ci, _ := players[i]["channel"].(float64)
		cj, _ := players[j]["channel"].(float64)
		if uint32(ci) != uint32(cj) {
			return uint32(ci) < uint32(cj)
		}
		ni, _ := players[i]["name"].(string)
		nj, _ := players[j]["name"].(string)
		return ni < nj
	})
	return localgm.JSON(200, map[string]any{"ok": true, "count": len(players), "connections": len(cs), "players": players})
}

// onlineStatus 在**本连接自己的主循环**里快照当前角色状态（5051 在线监控数据源）。
// worldSession 各字段只能被本协程读写，这里无需加锁。
func (c *gameConnection) onlineStatus() map[string]any {
	if c.worldState == nil || !c.bootstrapped || c.selectedCharacterID == 0 {
		return map[string]any{"in_game": false}
	}
	w := c.worldState
	var level int
	var ls struct {
		Level byte `json:"level"`
	}
	if json.Unmarshal(w.role.State, &ls) == nil {
		level = int(ls.Level)
	}
	since := c.connectedAt
	if since.IsZero() {
		since = time.Now()
	}
	st := map[string]any{
		"in_game":           true,
		"character_id":      c.selectedCharacterID,
		"name":              w.role.Name,
		"level":             level,
		"profession":        int(w.role.Profession),
		"account_id":        w.role.AccountID,
		"account_name":      c.loginAccount,
		"channel":           c.channel,
		"town":              w.state.Position.Town,
		"area":              w.state.Position.Area,
		"in_dungeon":        w.activeDungeon != nil,
		"dungeon_id":        uint32(0),
		"selecting_dungeon": w.selectingDungeon,
		"connected_since":   since.Format("2006-01-02 15:04:05"),
		"online_seconds":    int(time.Since(since).Seconds()),
		"ip":                c.peer,
	}
	if w.activeDungeon != nil {
		st["dungeon_id"] = w.activeDungeon.Definition.ID
	}
	return st
	// <<< [115US-MOD:fatigue]
}

type onlineGMRequest struct {
	Account   int64                `json:"account"`
	Character int64                `json:"character"`
	GrantID   string               `json:"grant_id"`
	Reason    string               `json:"reason"`
	Gold      uint32               `json:"gold"`
	Cera      int64                `json:"cera"`
	Items     []database.GrantItem `json:"items"`
	Level     int                  `json:"level"`
	Action    string               `json:"action"`
	Value     uint32               `json:"value"`
}

func (c *gameConnection) handleOnlineGM(call onlineGMCall) {
	// >>> [115US-MOD:online-count] 在线人数统计
	// /online-status 是在线监控的只读采集：不需要账号/角色匹配，每条连接都回答自己。
	if call.request.Path == "/online-status" {
		call.response <- onlineGMResponse{true, localgm.JSON(200, c.onlineStatus())}
		return
	}
	// <<< [115US-MOD:online-count]
	var req onlineGMRequest
	if e := json.Unmarshal(call.request.Body, &req); e != nil {
		call.response <- onlineGMResponse{true, localgm.Failure(400, e)}
		return
	}
	if c.worldState == nil || !c.bootstrapped || req.Character != c.selectedCharacterID || req.Account != c.worldState.role.AccountID {
		call.response <- onlineGMResponse{}
		return
	}
	if call.request.Path == "/api/gm/refresh-inventory" {
		call.response <- onlineGMResponse{true, c.refreshGMInventory(call.ctx, req)}
		return
	}
	result := c.applyOnlineGM(call.ctx, call.request, req)
	call.response <- onlineGMResponse{true, result}
}
func (c *gameConnection) applyOnlineGM(ctx context.Context, request localgm.Request, req onlineGMRequest) localgm.Result {
	fail := func(e error) localgm.Result { return localgm.Failure(400, e) }
	if req.Account <= 0 || req.Character <= 0 || len(req.GrantID) < 8 || len(req.GrantID) > 128 || strings.TrimSpace(req.Reason) == "" || len(req.Reason) > 500 || len(req.Items) > 100 {
		return fail(fmt.Errorf("账号、角色、操作编号、原因或物品数量无效"))
	}
	if err := ctx.Err(); err != nil {
		return fail(err)
	}
	switch request.Path {
	case "/api/grant":
		if req.Gold == 0 && req.Cera == 0 && len(req.Items) == 0 {
			return fail(fmt.Errorf("没有要发放的内容"))
		}
	case "/api/gm/level":
		if req.Level < 2 || req.Level > 255 || c.progressionService == nil {
			return fail(fmt.Errorf("等级无效"))
		}
	case "/api/gm/command":
		if req.Action != "gold_set" && req.Action != "cera_set" {
			return fail(fmt.Errorf("在线模式仅开放发物品、金币/点券和等级；其他修改请退出游戏后使用"))
		}
	default:
		return fail(fmt.Errorf("未开放的在线操作"))
	}
	if c.lootService == nil || c.gameStore == nil {
		return fail(fmt.Errorf("在线发放目录未就绪"))
	}
	details, _ := json.Marshal(request)
	grant := database.Grant{ID: req.GrantID, AccountID: req.Account, Character: req.Character, Reason: req.Reason, Operator: "gm-local-online", MaxCera: math.MaxInt32, Details: details}
	if request.Path == "/api/grant" {
		grant.Gold, grant.Cera, grant.Items = req.Gold, req.Cera, req.Items
	}
	if request.Path == "/api/gm/command" && req.Action == "cera_set" {
		if req.Value > math.MaxInt32 {
			return fail(fmt.Errorf("点券不能超过2147483647"))
		}
		balance, e := c.gameStore.AccountCera(ctx, req.Account)
		if e != nil {
			return fail(e)
		}
		grant.Cera = int64(req.Value) - int64(balance)
	}
	var threshold uint64
	if request.Path == "/api/gm/level" {
		var e error
		threshold, e = setlevel.LevelThreshold(c.progressionService.Catalog, byte(req.Level))
		if e != nil {
			return fail(e)
		}
	}
	backup, e := database.Backup(ctx, database.SQLiteTarget(c.onlineGM.database), filepath.Join(filepath.Dir(c.onlineGM.database), "gm-backups", "local"), nil)
	if e == nil {
		e = database.VerifyBackup(backup)
	}
	if e != nil {
		return fail(fmt.Errorf("自动备份失败，未修改：%w", e))
	}
	awarder := inventory.Awarder{Catalog: c.lootService.Catalog, Rules: c.lootService.BagRules, Equipment: c.lootService.Equipment}
	projection := c.characters
	if request.Path == "/api/gm/level" {
		projection, e = c.characters.WithEntryProjectionSnapshot(c.worldState.role)
		if e != nil {
			return fail(e)
		}
	}
	var plan []outboundPacket
	result, e := c.gameStore.ApplyGrantTx(ctx, grant, func(_ *database.Tx, role database.Character) (json.RawMessage, json.RawMessage, error) {
		role.WireID = c.worldState.role.WireID
		raw := role.State
		var e error
		switch request.Path {
		case "/api/grant":
			if req.Gold != 0 {
				raw, _, e = awarder.Grant(raw, 0, req.Gold)
				if e != nil {
					return nil, nil, e
				}
			}
			for _, it := range req.Items {
				if it.Template == 0 || it.Amount == 0 {
					return nil, nil, fmt.Errorf("物品编号或数量无效")
				}
				raw, _, e = awarder.Grant(raw, it.Template, it.Amount)
				if e != nil {
					return nil, nil, e
				}
			}
		case "/api/gm/level":
			raw, _, e = setlevel.ApplyLevel(role, byte(req.Level), threshold)
		case "/api/gm/command":
			if req.Action == "gold_set" {
				var bag inventory.Bag
				bag, e = inventory.ReadBag(raw)
				if e == nil {
					bag.Gold = req.Value
					raw, e = inventory.SaveBag(raw, bag)
				}
			}
		}
		if e != nil {
			return nil, nil, e
		}
		role.State = raw
		plan, e = c.onlineGMRefresh(role, request.Path == "/api/gm/level", projection)
		if e != nil {
			return nil, nil, e
		}
		if _, e = preparePackets(c.keys, plan); e != nil {
			return nil, nil, e
		}
		receipt, _ := json.Marshal(map[string]any{"request": request, "online": true})
		return raw, receipt, nil
	})
	if e != nil {
		return fail(e)
	}
	// Read the latest state on replay, never restore the receipt's older snapshot.
	role, e := c.gameStore.AdminCharacter(ctx, req.Character)
	if e != nil {
		return localgm.Failure(500, fmt.Errorf("修改已提交，刷新待重试：%w", e))
	}
	role.WireID = c.worldState.role.WireID
	c.worldState.role = role
	c.equipmentState.pendingGoldBody = nil // A delayed destruction notice must not replay an older wallet.
	plan, e = c.onlineGMRefresh(role, request.Path == "/api/gm/level", projection)
	if e == nil {
		for _, p := range plan {
			if p.Name == "online_gm_actor" {
				c.selectedBasic = append([]byte(nil), p.Payload...)
			}
			if p.Name == "appearance_attributes_restored" {
				c.selectedAddition = append([]byte(nil), p.Payload...)
			}
		}
	}
	if e == nil {
		var balance uint64
		balance, e = c.gameStore.AccountCera(ctx, req.Account)
		if e == nil {
			var b []byte
			b, e = protocol.CeraBalance(balance)
			if e == nil {
				plan = append(plan, outboundPacket{"online_gm_cera", 0, 53, b})
			}
		}
	}
	if e == nil {
		e = c.sendPlan(plan, c.logCharacterResponse)
	}
	if e != nil {
		return localgm.Failure(500, fmt.Errorf("修改已保存，客户端刷新失败；以相同操作编号重试或重登：%w", e))
	}
	c.event(map[string]any{"kind": "online_gm_applied", "character_id": req.Character, "grant_id": req.GrantID, "applied": result.Applied})
	return localgm.JSON(200, map[string]any{"ok": true, "applied": result.Applied, "grant_id": req.GrantID, "receipt": result.Receipt, "online": true, "client_refreshed": true, "backup": backup})
}
func (c *gameConnection) onlineGMRefresh(role database.Character, level bool, projection *character.Service) ([]outboundPacket, error) {
	bag, e := inventory.ReadBag(role.State)
	if e != nil {
		return nil, e
	}
	body, e := protocol.InventoryRestore(bag.Rows(), bag.Expansion)
	if e != nil {
		return nil, e
	}
	plan := []outboundPacket{{"online_gm_inventory", 0, 13, body}}
	for _, space := range []byte{1, 7} {
		p, e := inventory.EquipmentPayload(space, bag.Special[space], true)
		if e != nil {
			return nil, e
		}
		plan = append(plan, outboundPacket{"online_gm_special", 0, 13, p})
	}
	pets, e := inventory.PetContainerBody(bag, true)
	if e != nil {
		return nil, e
	}
	plan = append(plan, outboundPacket{"online_gm_pets", 0, 13, pets})
	if level {
		xp, e := character.ExperiencePayload(role)
		if e != nil {
			return nil, e
		}
		basic, e := projection.EntryBasicProbe(role, projection.ChannelContext)
		if e != nil {
			return nil, e
		}
		restore, e := appearanceRestore(projection, role)
		if e != nil {
			return nil, e
		}
		plan = append(plan, outboundPacket{"online_gm_experience", 0, 37, xp}, outboundPacket{"online_gm_actor", 0, 2, basic})
		plan = append(plan, restore...)
	}
	return plan, nil
}
