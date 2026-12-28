package main

import (
	"context"
	"crypto/sha256"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"fmt"
	"os"
	"strconv"
	"strings"
)

type gmInventoryEditStatus struct {
	Editable       bool   `json:"editable"`
	ServerRunning  bool   `json:"server_running"`
	ManagementBusy bool   `json:"management_busy"`
	Message        string `json:"message,omitempty"`
}

// 只查看当前存储的管理租约，不试占它，以免一次状态检查打断游戏服务启动。
//
// 判据只有一个（SQLite）：读库文件旁边的管理租约文件 —— 服务端启动时取并续租
// （见 internal/dbx/sqlite.go）。租约由本进程持有时算「另一项管理操作在保存」，
// 否则算「服务端在跑」。历史上 PostgreSQL 档读的是 pg_locks 里那把咨询锁，那条路径
// 已随 PostgreSQL 支持一起删除。
func (s *server) inventoryEditStatus(ctx context.Context) (gmInventoryEditStatus, error) {
	return readGMInventoryEditStatus(ctx, s.store.DB)
}

func readGMInventoryEditStatus(ctx context.Context, db dbx.DB) (gmInventoryEditStatus, error) {
	var status gmInventoryEditStatus
	holder, held, ok := dbx.LeaseHolder(db)
	if !ok || !held {
		// 没有租约 = 没有游戏服务在跑，也没有别的管理操作在写。
		status.Editable = true
		return status, nil
	}
	if holder == os.Getpid() {
		status.ManagementBusy = true
		status.Message = "另一项管理操作正在保存，请稍后重试"
		return status, nil
	}
	status.ServerRunning = true
	status.Message = "检测到游戏服务端正在运行，请停止服务端后再修改背包；SQLite 存档文件无需停止"
	return status, nil
}

// 直接保留原始 JSON，避免 GM 的兼容结构体丢掉上游新增的装备属性和期限字段。
type gmInventoryDocument struct {
	state, bag map[string]json.RawMessage
	special    map[string]json.RawMessage
	lists      []gmInventoryList
}

type gmInventoryList struct {
	collection string
	space      byte
	rows       []json.RawMessage
}

func readGMInventory(state json.RawMessage) (gmInventoryDocument, error) {
	doc := gmInventoryDocument{}
	if json.Unmarshal(state, &doc.state) != nil || doc.state == nil {
		return doc, fmt.Errorf("角色存档格式无效")
	}
	if len(doc.state["inventory"]) == 0 {
		return doc, nil
	}
	if json.Unmarshal(doc.state["inventory"], &doc.bag) != nil || doc.bag == nil {
		return doc, fmt.Errorf("角色没有可识别的背包存档")
	}
	var version string
	if json.Unmarshal(doc.bag["version"], &version) != nil || version != "ordinary-bag-v1" {
		return doc, fmt.Errorf("不支持的背包存档版本")
	}
	appendList := func(collection string, space byte, raw json.RawMessage) error {
		list := gmInventoryList{collection: collection, space: space}
		if len(raw) != 0 && json.Unmarshal(raw, &list.rows) != nil {
			return fmt.Errorf("背包容器 %s 格式无效", collection)
		}
		doc.lists = append(doc.lists, list)
		return nil
	}
	for _, collection := range []string{"items", "equipment", "worn"} {
		if err := appendList(collection, 0, doc.bag[collection]); err != nil {
			return doc, err
		}
	}
	if raw := doc.bag["special_equipment"]; len(raw) != 0 {
		if err := json.Unmarshal(raw, &doc.special); err != nil {
			return doc, fmt.Errorf("时装或宠物容器格式无效")
		}
	}
	for _, space := range []byte{1, 7} {
		if err := appendList("special_equipment", space, doc.special[strconv.Itoa(int(space))]); err != nil {
			return doc, err
		}
	}
	return doc, nil
}

func gmInventoryEntry(list gmInventoryList, raw json.RawMessage) (bagView, error) {
	entry := bagView{Collection: list.collection, Space: list.space, Worn: list.collection == "worn", Count: 1}
	var fields map[string]json.RawMessage
	if json.Unmarshal(raw, &fields) != nil || fields == nil {
		return entry, fmt.Errorf("背包物品记录格式无效")
	}
	seen := map[string]bool{}
	for key, value := range fields {
		name := strings.ToLower(key)
		var target any
		switch name {
		case "slot":
			target = &entry.Slot
		case "template":
			target = &entry.ID
		case "group":
			target = &entry.Group
		case "amount":
			if list.collection == "items" {
				target = &entry.Count
			}
		}
		if target != nil {
			if seen[name] || string(value) == "null" || json.Unmarshal(value, target) != nil {
				return entry, fmt.Errorf("背包物品字段 %s 无效或重复", key)
			}
			seen[name] = true
		}
	}
	if !seen["slot"] || entry.ID == 0 || entry.Count == 0 || (list.collection == "items" && !seen["amount"]) {
		return entry, fmt.Errorf("背包物品缺少位置、模板或数量")
	}
	canonical, err := json.Marshal(fields)
	if err != nil {
		return entry, err
	}
	entry.Revision = fmt.Sprintf("%x", sha256.Sum256(canonical))
	entry.Name = fmt.Sprintf("物品 %d", entry.ID)
	return entry, nil
}

func (s *server) gmInventoryView(state json.RawMessage) ([]bagView, error) {
	doc, err := readGMInventory(state)
	if err != nil {
		return nil, err
	}
	rows := []bagView{}
	for _, list := range doc.lists {
		for _, raw := range list.rows {
			item, err := gmInventoryEntry(list, raw)
			if err != nil {
				return nil, err
			}
			rows = append(rows, s.bagEntry(item))
		}
	}
	return rows, nil
}

func (s *server) editGMInventory(state json.RawMessage, req manageRequest) (json.RawMessage, json.RawMessage, error) {
	doc, err := readGMInventory(state)
	if err != nil {
		return nil, nil, err
	}
	listIndex, rowIndex := -1, -1
	var target bagView
	for li, list := range doc.lists {
		if list.collection != req.Collection || list.space != req.Space {
			continue
		}
		for ri, raw := range list.rows {
			item, err := gmInventoryEntry(list, raw)
			if err != nil {
				return nil, nil, err
			}
			if item.Slot != req.Slot || item.Group != req.Group {
				continue
			}
			if listIndex >= 0 {
				return nil, nil, fmt.Errorf("同一位置存在重复物品，拒绝修改")
			}
			listIndex, rowIndex, target = li, ri, s.bagEntry(item)
		}
	}
	if listIndex < 0 || target.ID != req.Template || target.Revision != req.Revision || req.ExpectedAmount == nil || target.Count != *req.ExpectedAmount {
		return nil, nil, fmt.Errorf("物品或数量已变化，请刷新背包后重新操作")
	}
	list := &doc.lists[listIndex]
	before := append(json.RawMessage(nil), list.rows[rowIndex]...)
	var after json.RawMessage = []byte("null")
	if req.Action == "inventory.amount" {
		if req.Collection != "items" || !target.CanEditCount || req.Amount == 0 || req.Amount > target.StackLimit {
			return nil, nil, fmt.Errorf("只能修改可堆叠物品，数量须为 1 至 %d", target.StackLimit)
		}
		if req.Amount == target.Count {
			return nil, nil, fmt.Errorf("数量没有变化")
		}
		var fields map[string]json.RawMessage
		if err := json.Unmarshal(before, &fields); err != nil {
			return nil, nil, err
		}
		for key := range fields {
			if strings.EqualFold(key, "amount") {
				fields[key] = json.RawMessage(strconv.FormatUint(uint64(req.Amount), 10))
			}
		}
		after, err = json.Marshal(fields)
		list.rows[rowIndex] = after
	} else if req.Action == "inventory.delete" {
		list.rows = append(list.rows[:rowIndex], list.rows[rowIndex+1:]...)
	} else {
		return nil, nil, fmt.Errorf("不支持的背包操作")
	}
	if err != nil {
		return nil, nil, err
	}
	updatedList, err := json.Marshal(list.rows)
	if err != nil {
		return nil, nil, err
	}
	if list.collection == "special_equipment" {
		doc.special[strconv.Itoa(int(list.space))] = updatedList
		doc.bag["special_equipment"], err = json.Marshal(doc.special)
	} else {
		doc.bag[list.collection] = updatedList
	}
	if err != nil {
		return nil, nil, err
	}
	doc.state["inventory"], err = json.Marshal(doc.bag)
	if err != nil {
		return nil, nil, err
	}
	updated, err := json.Marshal(doc.state)
	if err != nil {
		return nil, nil, err
	}
	receipt, err := json.Marshal(map[string]any{"action": req.Action, "item": target, "before": before, "after": after})
	return updated, receipt, err
}
