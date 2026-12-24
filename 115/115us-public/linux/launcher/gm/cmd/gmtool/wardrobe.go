package main

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/admin"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"errors"
	"fmt"
	"reflect"
	"sort"
	"strconv"
	"strings"
)

type wardrobePolicy struct {
	IDs      []uint32 `json:"ids"`
	Parts    []string `json:"parts"`
	Sets     []string `json:"sets"`
	Keywords []string `json:"keywords"`
}
type wardrobeItem struct {
	ID   uint32   `json:"id"`
	Name string   `json:"name"`
	Part string   `json:"part"`
	Sets []string `json:"sets"`
}
type wardrobeLook struct {
	Source     string         `json:"source"`
	Profession int            `json:"profession"`
	GrowType   int            `json:"grow_type"`
	Items      []wardrobeItem `json:"items"`
}
type wardrobeRequest struct {
	CheckOnly bool           `json:"check_only"`
	Account   int64          `json:"account"`
	Character int64          `json:"character"`
	ID        string         `json:"id"`
	Source    string         `json:"source"`
	Items     []uint32       `json:"items"`
	Price     int64          `json:"price"`
	Policy    wardrobePolicy `json:"policy"`
}

func (p wardrobePolicy) allows(it wardrobeItem) bool {
	for _, id := range p.IDs {
		if id == it.ID {
			return false
		}
	}
	for _, part := range p.Parts {
		if part == it.Part {
			return false
		}
	}
	for _, word := range p.Keywords {
		if word != "" && strings.Contains(strings.ToLower(it.Name), strings.ToLower(word)) {
			return false
		}
	}
	for _, set := range p.Sets {
		for _, member := range it.Sets {
			if set == member {
				return false
			}
		}
	}
	return true
}
func (s *server) wardrobeCatalogs() error {
	var err error
	if s.avatarMap == nil {
		s.avatarMap, err = loadCurrentAvatarMap(s.paths)
		if err != nil {
			return err
		}
	}
	if s.avatarMap == nil {
		return fmt.Errorf("缺少当前 PVF 时装目录")
	}
	if s.avatarSets == nil {
		s.avatarSets, err = loadAvatarSets(s.paths)
		if err != nil {
			return err
		}
	}
	if s.wardrobeMembership == nil {
		s.wardrobeMembership = map[uint32][]string{}
		for pool, ids := range s.avatarSets.Pools {
			for _, id := range ids {
				s.wardrobeMembership[id] = append(s.wardrobeMembership[id], pool)
			}
		}
		for _, set := range s.avatarSets.Sets {
			for _, id := range set.Items {
				s.wardrobeMembership[id] = append(s.wardrobeMembership[id], set.ID)
				if set.Box != 0 {
					s.wardrobeMembership[id] = append(s.wardrobeMembership[id], "box:"+strconv.FormatUint(uint64(set.Box), 10))
				}
			}
		}
	}
	return nil
}
func (s *server) wardrobeEntry(id uint32, p appearanceProfile) (wardrobeItem, error) {
	e, ok := s.avatarMap.lookup(id)
	item, exists := s.index.Get(id)
	if !ok || !exists || item.Kind != "avatar" || e.Transparent || isDefaultAppearanceItem(s.index, id) || !e.matchesProfile(p) {
		return wardrobeItem{}, fmt.Errorf("时装 %d 不可用：克隆、默认件、非时装或职业不符", id)
	}
	if len(item.Jobs) > 0 {
		allowed := false
		for _, j := range item.Jobs {
			if j == "[all]" || strings.Trim(j, "[] ") == p.AnimationJob {
				allowed = true
			}
		}
		if !allowed {
			return wardrobeItem{}, fmt.Errorf("时装 %d 不适用于该职业", id)
		}
	}
	return wardrobeItem{ID: id, Name: item.Name, Part: e.Part, Sets: s.wardrobeMembership[id]}, nil
}

// wardrobeWornEntry 是「读取游戏内穿戴」专用校验：玩家已经穿在身上的时装必然属于
// 当前角色，因此不再按工坊购买时的职业/成长类型口径过滤，只排除透明时装、默认件、
// 非时装和索引里查不到的条目；外观定义缺失时按物品 ID 单独占一个部位，避免被去重。
// 返回 skipReason 为空表示按规则静默忽略，不需要向玩家报告。
func (s *server) wardrobeWornEntry(id uint32) (wardrobeItem, bool, string) {
	item, exists := s.index.Get(id)
	if !exists {
		return wardrobeItem{}, false, "当前 PVF 中找不到该物品"
	}
	if item.Kind != "avatar" {
		return wardrobeItem{}, false, ""
	}
	if isDefaultAppearanceItem(s.index, id) {
		return wardrobeItem{}, false, ""
	}
	e, ok := s.avatarMap.lookup(id)
	if !ok {
		return wardrobeItem{ID: id, Name: item.Name, Part: "id:" + strconv.FormatUint(uint64(id), 10), Sets: s.wardrobeMembership[id]}, true, ""
	}
	if e.Transparent {
		return wardrobeItem{}, false, "透明时装没有可复现的外观"
	}
	part := e.Part
	if part == "" {
		part = "id:" + strconv.FormatUint(uint64(id), 10)
	}
	return wardrobeItem{ID: id, Name: item.Name, Part: part, Sets: s.wardrobeMembership[id]}, true, ""
}
func (s *server) wardrobeValidate(ctx context.Context, req wardrobeRequest) (wardrobeLook, error) {
	out := wardrobeLook{Source: s.loot.Source.Checksum, Items: []wardrobeItem{}}
	if req.Source == "" || req.Source != out.Source {
		return out, fmt.Errorf("本机 PVF 与服务器版本不一致，请更新游戏资源后重试")
	}
	if len(req.Items) < 1 || len(req.Items) > 11 {
		return out, fmt.Errorf("每套搭配需要 1～11 件非克隆时装")
	}
	role, err := s.gmRole(ctx, req.Account, req.Character)
	if err != nil {
		return out, err
	}
	out.Profession = int(role.Profession)
	p, err := s.resolveRoleAppearance(ctx, req.Account, req.Character, "")
	if err != nil {
		return out, err
	}
	out.GrowType = p.GrowType
	if err = s.wardrobeCatalogs(); err != nil {
		return out, err
	}
	parts := map[string]bool{}
	for _, id := range req.Items {
		it, err := s.wardrobeEntry(id, p)
		if err != nil {
			return out, err
		}
		if parts[it.Part] {
			return out, fmt.Errorf("同一部位只能选择一件时装")
		}
		parts[it.Part] = true
		if !req.Policy.allows(it) {
			return out, fmt.Errorf("时装 %d 已被运营规则屏蔽", id)
		}
		out.Items = append(out.Items, it)
	}
	sort.Slice(out.Items, func(i, j int) bool { return out.Items[i].ID < out.Items[j].ID })
	return out, nil
}
// wardrobeWornItems 读取角色当前穿戴的实际外观编号。
// 克隆时装本身没有外观，客户端画的是存档里记录的克隆源，因此这里也取克隆源编号；
// 克隆源缺失时只记录原编号，由调用方提示不可复现。
func wardrobeWornItems(state json.RawMessage) ([]uint32, []uint32, error) {
	var fields map[string]json.RawMessage
	if json.Unmarshal(state, &fields) != nil || fields == nil {
		return nil, nil, fmt.Errorf("角色存档格式无效")
	}
	if len(fields["inventory"]) == 0 {
		return nil, nil, nil
	}
	type wornSource struct {
		Slot     uint16 `json:"slot"`
		Template uint32 `json:"template"`
	}
	var bag struct {
		Worn []struct {
			Slot     uint16      `json:"slot"`
			Template uint32      `json:"template"`
			Clone    *wornSource `json:"clone_source"`
		} `json:"worn"`
		Special map[string][]wornSource `json:"special_equipment"`
	}
	if err := json.Unmarshal(fields["inventory"], &bag); err != nil {
		return nil, nil, fmt.Errorf("角色背包存档格式无效")
	}
	sort.Slice(bag.Worn, func(i, j int) bool { return bag.Worn[i].Slot < bag.Worn[j].Slot })
	ids, missing := []uint32{}, []uint32{}
	for _, row := range bag.Worn {
		id := row.Template
		if row.Clone != nil {
			id = 0
			for _, source := range bag.Special["1"] {
				if source.Slot == row.Clone.Slot && source.Template == row.Clone.Template {
					id = source.Template
					break
				}
			}
			if id == 0 {
				missing = append(missing, row.Template)
				continue
			}
		}
		if id != 0 {
			ids = append(ids, id)
		}
	}
	return ids, missing, nil
}

// wardrobeEquipped 把角色在游戏里实际穿戴的时装载入工坊搭配。
// 默认件、克隆源缺失件与非时装不计入；其余按工坊同一套规则校验部位与职业。
func (s *server) wardrobeEquipped(ctx context.Context, req wardrobeRequest) (any, error) {
	role, err := s.gmRole(ctx, req.Account, req.Character)
	if err != nil {
		return nil, fmt.Errorf("读取角色失败：%w", err)
	}
	profile, err := s.resolveRoleAppearance(ctx, req.Account, req.Character, "")
	if err != nil {
		return nil, err
	}
	if err = s.wardrobeCatalogs(); err != nil {
		return nil, err
	}
	ids, missing, err := wardrobeWornItems(role.State)
	if err != nil {
		return nil, err
	}
	items, skipped := []wardrobeItem{}, []map[string]any{}
	skippedReason := func(id uint32, reason string) {
		name := fmt.Sprintf("物品 %d", id)
		if item, ok := s.index.Get(id); ok && item.Name != "" {
			name = item.Name
		}
		skipped = append(skipped, map[string]any{"id": id, "name": name, "reason": reason})
	}
	for _, id := range missing {
		skippedReason(id, "克隆时装在存档里找不到克隆源外观")
	}
	parts := map[string]bool{}
	for _, id := range ids {
		entry, ok, reason := s.wardrobeWornEntry(id)
		if !ok {
			if reason != "" {
				skippedReason(id, reason)
			}
			continue
		}
		if parts[entry.Part] {
			continue
		}
		parts[entry.Part] = true
		items = append(items, entry)
	}
	sort.Slice(items, func(i, j int) bool { return items[i].ID < items[j].ID })
	return map[string]any{
		"items": items, "skipped": skipped, "source": s.loot.Source.Checksum,
		"profession": int(role.Profession), "grow_type": profile.GrowType,
	}, nil
}

func (s *server) bridgeWardrobe(method string, body json.RawMessage) (any, error) {
	var req wardrobeRequest
	if err := json.Unmarshal(body, &req); err != nil {
		return nil, err
	}
	ctx := context.Background()
	if method == "wardrobe.equipped" {
		return s.wardrobeEquipped(ctx, req)
	}
	if method == "wardrobe.validate" {
		return s.wardrobeValidate(ctx, req)
	}
	if method != "wardrobe.purchase" || req.Price < 0 || req.Price > 1000000000 || !strings.HasPrefix(req.ID, fmt.Sprintf("wardrobe:%d:", req.Account)) || len(req.ID) > 100 {
		return nil, fmt.Errorf("时装订单参数无效")
	}
	ids := append([]uint32(nil), req.Items...)
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	g := storage.Grant{ID: req.ID, AccountID: req.Account, Character: req.Character, Delivery: "mail", Cera: -req.Price, Operator: "player-wardrobe", Reason: "时装工坊 / PVF " + req.Source}
	for _, id := range ids {
		g.Items = append(g.Items, storage.GrantItem{Template: id, Amount: 1})
	}
	// Read a committed receipt before current policy validation, so a lost HTTP
	// response remains recoverable even after an operator changes the blacklist.
	var previous, receipt []byte
	err := s.store.DB.QueryRow(ctx, dbx.Portable(`SELECT request,receipt FROM admin_grants WHERE grant_id=$1`).Op("时装购买回执"), g.ID).Scan(&previous, &receipt)
	if err == nil {
		var old storage.Grant
		var r admin.Receipt
		if json.Unmarshal(previous, &old) != nil || !reflect.DeepEqual(old, g) {
			return nil, fmt.Errorf("订单号已用于不同购买")
		}
		if err = json.Unmarshal(receipt, &r); err != nil {
			return nil, err
		}
		balance, e := s.store.AccountCera(ctx, req.Account)
		if e != nil {
			return nil, e
		}
		r.Cera = balance
		return map[string]any{"ok": true, "applied": false, "receipt": r, "price": req.Price, "balance": r.Cera}, nil
	}
	if !errors.Is(err, dbx.ErrNoRows) {
		return nil, err
	}
	if req.CheckOnly {
		return map[string]any{"not_paid": true}, nil
	}
	look, err := s.wardrobeValidate(ctx, req)
	if err != nil {
		return nil, err
	}
	// Mail inserts have no character-state mutation, so they are safe while a
	// player is online. The existing SQLite grant transaction owns the debit.
	r, applied, err := s.admin.ApplyMailPurchase(ctx, g, func(tx dbx.Tx, role storage.Character) error {
		// 5051 and gmbridge share this SQLite file. Reading policy under the
		// debit/mail write transaction closes the admin-edit race window.
		var raw string
		if err := tx.QueryRow(ctx, dbx.Portable(`SELECT data FROM wardrobe_config ORDER BY revision DESC LIMIT 1`).Op("购买事务核对工坊规则")).Scan(&raw); err != nil {
			return fmt.Errorf("请先启动配套 5051 服务初始化工坊：%w", err)
		}
		var cfg struct {
			Price  int64          `json:"price"`
			Policy wardrobePolicy `json:"policy"`
		}
		if err := json.Unmarshal([]byte(raw), &cfg); err != nil {
			return err
		}
		if cfg.Price != req.Price {
			return fmt.Errorf("售价已变更，请重新确认")
		}
		if int(role.Profession) != look.Profession {
			return fmt.Errorf("角色职业已变更，请重新选择搭配")
		}
		for _, it := range look.Items {
			if !cfg.Policy.allows(it) {
				return fmt.Errorf("时装 %d 已被新规则屏蔽", it.ID)
			}
		}
		return nil
	})
	if err != nil {
		if strings.Contains(err.Error(), "balance would go negative") {
			return nil, fmt.Errorf("点券不足，未发送邮件，请充值后重试原订单")
		}
		return nil, fmt.Errorf("购买未获得成功回执，请查询原订单：%w", err)
	}
	return map[string]any{"ok": true, "applied": applied, "receipt": r, "price": req.Price, "balance": r.Cera}, nil
}
func (s *server) wardrobeLocalCatalog(req bridgeRequest) (any, error) {
	if !s.resourcesOnly || s.resourceProfile == nil {
		return nil, fmt.Errorf("此目录仅供本机资源管道")
	}
	if err := s.wardrobeCatalogs(); err != nil {
		return nil, err
	}
	if req.Method == "wardrobe.resolve" {
		var r struct {
			IDs    []uint32       `json:"ids"`
			Policy wardrobePolicy `json:"policy"`
		}
		if err := json.Unmarshal(req.Body, &r); err != nil {
			return nil, err
		}
		if len(r.IDs) < 1 || len(r.IDs) > 11 {
			return nil, fmt.Errorf("搭配需为 1～11 件")
		}
		items := []wardrobeItem{}
		parts := map[string]bool{}
		for _, id := range r.IDs {
			it, err := s.wardrobeEntry(id, *s.resourceProfile)
			if err != nil {
				return nil, err
			}
			if !r.Policy.allows(it) || parts[it.Part] {
				return nil, fmt.Errorf("搭配包含屏蔽物品或重复部位")
			}
			parts[it.Part] = true
			items = append(items, it)
		}
		return map[string]any{"items": items, "source": s.loot.Source.Checksum}, nil
	}
	var policy wardrobePolicy
	if len(req.Body) > 0 {
		if err := json.Unmarshal(req.Body, &policy); err != nil {
			return nil, err
		}
	}
	q := strings.ToLower(strings.TrimSpace(req.Query.Get("q")))
	part := req.Query.Get("part")
	page := atoiDefault(req.Query.Get("page"), 1)
	if page < 1 || page > 100000 {
		return nil, fmt.Errorf("页码无效")
	}
	items := []wardrobeItem{}
	total := 0
	for _, v := range s.index.items {
		if part != "" {
			e, ok := s.avatarMap.lookup(v.ID)
			if !ok || e.Part != part {
				continue
			}
		}
		if q != "" && !strings.Contains(strings.ToLower(v.Name), q) && !strings.Contains(strconv.FormatUint(uint64(v.ID), 10), q) {
			continue
		}
		it, err := s.wardrobeEntry(v.ID, *s.resourceProfile)
		if err != nil || !policy.allows(it) {
			continue
		}
		if total >= (page-1)*30 && len(items) < 30 {
			items = append(items, it)
		}
		total++
	}
	return map[string]any{"items": items, "total": total, "page": page, "source": s.loot.Source.Checksum}, nil
}
