package main

import (
	"bufio"
	"bytes"
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/admin"
	"dfolauncher/gm/internal/servercompat/inventory"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"
)

// 管道只接受固定管理方法；不暴露任意 SQL、文件路径或浏览器服务。
type bridgeRequest struct {
	Method  string             `json:"method"`
	Query   url.Values         `json:"query"`
	Body    json.RawMessage    `json:"body"`
	Profile *appearanceProfile `json:"profile,omitempty"`
}

func (s *server) serveBridge(in io.Reader, out io.Writer) error {
	scan := bufio.NewScanner(in)
	scan.Buffer(make([]byte, 4096), 1<<20)
	enc := json.NewEncoder(out)
	ready := map[string]any{"version": 1, "ready": true, "resource_dir": filepath.Dir(s.paths.itemIndex), "data_source": s.paths.dataSource, "pvf_checksum": s.loot.Source.Checksum}
	if s.resourcesOnly {
		ready["warnings"] = desktopResourceWarnings()
	}
	if err := enc.Encode(ready); err != nil {
		return err
	}
	for scan.Scan() {
		var req bridgeRequest
		if err := json.Unmarshal(scan.Bytes(), &req); err != nil {
			if err = enc.Encode(map[string]any{"error": "管理请求格式错误"}); err != nil {
				return err
			}
			continue
		}
		result, err := s.bridgeCall(req)
		if err != nil {
			result = map[string]any{"error": err.Error()}
		}
		if err = enc.Encode(result); err != nil {
			return err
		}
	}
	return scan.Err()
}

func (s *server) bridgeCall(req bridgeRequest) (any, error) {
	if s.resourcesOnly {
		if !desktopResourceMethod(req.Method) {
			return nil, fmt.Errorf("资源组件不允许存档或云端操作：%s", req.Method)
		}
		// Resource-only previews use local PVF definitions, never a cloud profile.
		profile, err := s.localAppearanceProfile(req)
		if err != nil {
			return nil, err
		}
		s.resourceProfile = profile
		defer func() { s.resourceProfile = nil }()
	}
	if req.Method == "wardrobe.prepare" {
		if err := s.wardrobeCatalogs(); err != nil {
			return nil, err
		}
		return map[string]any{"ready": true, "source": s.loot.Source.Checksum}, nil
	}
	if req.Method == "wardrobe.catalog" || req.Method == "wardrobe.resolve" {
		return s.wardrobeLocalCatalog(req)
	}
	if req.Method == "wardrobe.validate" || req.Method == "wardrobe.purchase" || req.Method == "wardrobe.equipped" {
		return s.bridgeWardrobe(req.Method, req.Body)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 25*time.Second)
	defer cancel()
	if req.Method == "character.equipped" {
		return s.bridgeCharacterEquipped(ctx, req.Body)
	}
	if req.Method == "character.fame" {
		return s.bridgeCharacterFame(ctx, req.Body)
	}
	if isDifficultyMethod(req.Method) {
		return s.callDifficulty(req)
	}
	if req.Method == "metadata" {
		return s.bridgeMetadata(ctx)
	}
	if req.Method == "manage" {
		return s.manage(ctx, req.Body)
	}
	if req.Method == "inventory.status" {
		return s.inventoryEditStatus(ctx)
	}
	if req.Method == "character.edit" {
		return s.editCharacter(ctx, req.Body)
	}
	if req.Method == "equipment.send" {
		release, err := s.store.HoldAdminGuard(ctx, true)
		if err != nil {
			return nil, err
		}
		defer release()
		var instance admin.EquipmentInstanceRequest
		if err = json.Unmarshal(req.Body, &instance); err != nil {
			return nil, fmt.Errorf("装备实例发放参数错误")
		}
		receipt, applied, err := s.admin.ApplyEquipmentInstance(ctx, instance)
		if err != nil {
			return nil, err
		}
		return map[string]any{
			"ok": true, "applied": applied,
			"message":  equipmentInstanceMessage(applied, []admin.EquipmentInstanceReceipt{receipt}),
			"grant_id": receipt.Grant, "receipt": receipt,
			"note": equipmentInstanceNote([]admin.EquipmentInstanceReceipt{receipt}),
		}, nil
	}
	// 列表页的批量入口：每行自带模式/等级/属性，整批一笔事务，报错带行号。
	if req.Method == "equipment.send.batch" {
		release, err := s.store.HoldAdminGuard(ctx, true)
		if err != nil {
			return nil, err
		}
		defer release()
		var batch admin.EquipmentInstanceBatchRequest
		if err = json.Unmarshal(req.Body, &batch); err != nil {
			return nil, fmt.Errorf("装备实例批量发放参数错误")
		}
		receipt, applied, err := s.admin.ApplyEquipmentInstanceBatch(ctx, batch)
		if err != nil {
			return nil, err
		}
		return map[string]any{
			"ok": true, "applied": applied,
			"message":  equipmentInstanceMessage(applied, receipt.Items),
			"grant_id": receipt.Grant, "receipts": receipt.Items,
			"note": equipmentInstanceNote(receipt.Items),
		}, nil
	}
	if req.Method == "character.options" || req.Method == "quests.mainline.preview" {
		account, _ := strconv.ParseInt(req.Query.Get("account"), 10, 64)
		id, _ := strconv.ParseInt(req.Query.Get("id"), 10, 64)
		if req.Method == "character.options" {
			return s.characterOptions(ctx, account, id)
		}
		level, err := strconv.ParseUint(req.Query.Get("level"), 10, 8)
		if err != nil || level == 0 {
			return nil, fmt.Errorf("主线目标等级无效")
		}
		return s.previewMainline(ctx, account, id, byte(level))
	}
	if req.Method == "quests.prerequisites.preview" {
		account, _ := strconv.ParseInt(req.Query.Get("account"), 10, 64)
		id, _ := strconv.ParseInt(req.Query.Get("id"), 10, 64)
		target, err := strconv.ParseUint(req.Query.Get("quest"), 10, 16)
		if err != nil || target == 0 || target == 65535 {
			return nil, fmt.Errorf("请选择有效任务")
		}
		return s.previewQuestPrerequisites(ctx, account, id, uint16(target))
	}
	if req.Method == "items" {
		return s.bridgeItems(req.Query)
	}
	if req.Method == "item" {
		return s.bridgeItem(req.Query.Get("id"))
	}
	// 物品图标：按需解 NPK 单帧，返回 base64 PNG（带落盘缓存）。
	// >>> [115US-MOD:gmbridge-token] gmbridge令牌鉴权
	// no-icons（默认启用）时直接拒绝：网页端不需要图标，避免 NPK 解码开销。
	// <<< [115US-MOD:gmbridge-token]
	if req.Method == "item.icon" {
		// >>> [115US-MOD:gmbridge-token] gmbridge令牌鉴权
		if s.noIcons {
			return nil, fmt.Errorf("物品图标功能已禁用（-no-icons）")
		}
		// <<< [115US-MOD:gmbridge-token]
		id, err := strconv.ParseInt(req.Query.Get("id"), 10, 64)
		if err != nil || id <= 0 {
			return nil, fmt.Errorf("图标请求缺少有效的物品 ID")
		}
		return s.iconBase64(id)
	}
	// 时装工作室：按职业 + 时装物品列表合成角色外观，返回各层每帧的 PNG（base64）与坐标。
	if req.Method == "appearance.preview" {
		return s.bridgeAppearancePreview(req.Body)
	}
	// 时装搭配分享码：把一套时装的模板 ID 编成短码 / 把短码还原成试穿列表。
	// 两件都只算不写（见 avatar_share.go）—— 要不要邮件发送仍由玩家自己点。
	if req.Method == "appearance.share" {
		return s.bridgeAvatarShare(req.Body)
	}
	if req.Method == "appearance.share.apply" {
		return s.bridgeAvatarShareApply(req.Body)
	}
	// 悬停详情卡：基础信息来自索引（已由部位/职业/品质表补全），装备参数来自装备目录字段表。
	if req.Method == "item.detail" {
		id, err := strconv.ParseUint(req.Query.Get("id"), 10, 32)
		if err != nil || id == 0 {
			return nil, fmt.Errorf("详情请求缺少有效的物品 ID")
		}
		return s.bridgeItemDetail(uint32(id))
	}
	if req.Method == "quests" || req.Method == "materials" {
		account, _ := strconv.ParseInt(req.Query.Get("account"), 10, 64)
		id, _ := strconv.ParseInt(req.Query.Get("id"), 10, 64)
		if account <= 0 {
			return nil, fmt.Errorf("请选择账号")
		}
		if req.Method == "materials" {
			if id > 0 {
				if _, err := s.gmRole(ctx, account, id); err != nil {
					return nil, err
				}
			}
			raw, err := s.store.AccountMaterials(ctx, account)
			if errors.Is(err, dbx.ErrNoRows) {
				raw, err = nil, nil
			}
			if err != nil {
				return nil, err
			}
			materials, err := inventory.ReadAccountMaterials(raw)
			if err != nil {
				return nil, err
			}
			rows := []map[string]any{}
			for _, template := range inventory.AccountMaterialTemplates() {
				slot, _ := inventory.AccountMaterialSlot(template)
				name := fmt.Sprintf("材料 %d", template)
				if item, found := s.index.Get(template); found && item.Name != "" {
					name = item.Name
				}
				rows = append(rows, map[string]any{"slot": slot, "template": template, "name": name, "amount": materials.Counts[slot]})
			}
			return map[string]any{"items": rows}, nil
		}
		if id <= 0 {
			return nil, fmt.Errorf("请选择角色")
		}
		return s.gmQuestList(ctx, account, id)
	}
	handlers := map[string]http.HandlerFunc{
		"prepare":  s.handleOverview,
		"overview": s.handleOverview, "characters": s.handleCharacters,
		"character": s.handleCharacter, "filters": s.handleFilters,
		"history": s.handleHistory, "grant": s.handleGrant,
	}
	handler, ok := handlers[req.Method]
	if !ok {
		return nil, fmt.Errorf("不支持的管理操作：%s", req.Method)
	}
	method := http.MethodGet
	if req.Method == "grant" {
		release, err := s.store.HoldAdminGuard(ctx, true)
		if err != nil {
			return nil, err
		}
		defer release()
		var grant grantRequest
		if err = json.Unmarshal(req.Body, &grant); err != nil {
			return nil, fmt.Errorf("发放参数错误")
		}
		if len(grant.ID) < 16 || len(grant.ID) > 100 || !strings.HasPrefix(grant.ID, "launcher-") {
			return nil, fmt.Errorf("发放缺少有效的操作流水号")
		}
		if len(grant.Items) > 100 || grant.Cera < 0 || (grant.Gold == 0 && grant.Cera == 0 && len(grant.Items) == 0) {
			return nil, fmt.Errorf("请选择有效的发放内容，单次最多 100 种物品")
		}
		for _, item := range grant.Items {
			if item.Template == 0 || item.Amount == 0 {
				return nil, fmt.Errorf("物品及数量必须大于零")
			}
		}
		// 重试必须保留同一流水号与内容，不能把另一笔操作误认为已成功。
		var previous []byte
		err = s.store.DB.QueryRow(ctx, dbx.Portable(`SELECT request FROM admin_grants WHERE grant_id=$1`).
			Op("读回发放请求"), grant.ID).Scan(&previous)
		if err != nil && !errors.Is(err, dbx.ErrNoRows) {
			return nil, err
		}
		if err == nil {
			var old struct {
				Account   int64           `json:"account_id"`
				Character int64           `json:"character_id"`
				Delivery  string          `json:"delivery"`
				Gold      uint32          `json:"gold"`
				Cera      int64           `json:"cera"`
				Items     json.RawMessage `json:"items"`
			}
			if err = json.Unmarshal(previous, &old); err != nil {
				return nil, err
			}
			if len(grant.Items) == 0 {
				grant.Items = nil
			}
			items, _ := json.Marshal(grant.Items)
			var a, b any
			_ = json.Unmarshal(items, &a)
			_ = json.Unmarshal(old.Items, &b)
			aa, _ := json.Marshal(a)
			bb, _ := json.Marshal(b)
			if old.Account != grant.Account || old.Character != grant.Character || old.Delivery != grant.Delivery || old.Gold != grant.Gold || old.Cera != grant.Cera || !bytes.Equal(aa, bb) {
				return nil, fmt.Errorf("流水号已用于不同发放，请刷新后重试")
			}
		}
		method = http.MethodPost
	}
	r, err := http.NewRequestWithContext(ctx, method, "http://gm.local/api/"+req.Method+"?"+req.Query.Encode(), bytes.NewReader(req.Body))
	if err != nil {
		return nil, err
	}
	w := httptest.NewRecorder()
	handler(w, r)
	return json.RawMessage(w.Body.Bytes()), nil
}

// 独立分页查询不沿用旧面板的低等级默认过滤；每页有明确总数。
func (s *server) bridgeItems(q url.Values) (any, error) {
	started := time.Now()
	if s.resourcesOnly && q.Get("category") == "avatar" {
		fmt.Fprintln(os.Stderr, "GM_CATALOG: 筛选本机时装索引（选中试穿时解码贴图）")
		defer func() {
			fmt.Fprintf(os.Stderr, "GM_CATALOG: 本机时装目录返回，耗时%s\n", time.Since(started).Round(time.Millisecond))
		}()
	}
	var appearance *appearanceProfile
	if q.Get("category") == "avatar" {
		account, _ := strconv.ParseInt(q.Get("account"), 10, 64)
		characterID, _ := strconv.ParseInt(q.Get("character"), 10, 64)
		profile, err := s.resolveRoleAppearance(context.Background(), account, characterID, q.Get("preview_job"))
		if err != nil {
			return nil, err
		}
		appearance = &profile
		if s.avatarMap == nil {
			s.avatarMap, err = loadCurrentAvatarMap(s.paths)
			if err != nil {
				return nil, err
			}
		}
		if s.avatarMap == nil {
			return nil, fmt.Errorf("时装外观目录不可用")
		}
		if q.Get("avatar_mode") == "sets" {
			return s.bridgeAvatarSets(q, profile)
		}
	}
	f := ItemFilter{Q: strings.TrimSpace(q.Get("q")), Type: q.Get("type"), Slot: q.Get("slot"),
		LevelMin: atoiDefault(q.Get("level_min"), 0), LevelMax: atoiDefault(q.Get("level_max"), 0)}
	if q.Get("category") == "pet" && q.Get("pet_type") != "" && petCategoryLabel(q.Get("pet_type")) == "" {
		return nil, fmt.Errorf("宠物分类无效")
	}
	if raw := q.Get("rarity"); raw != "" {
		n, ok := s.index.RarityIndex(raw)
		if raw == "unknown" {
			n, ok = -1, true
		}
		if !ok {
			return nil, fmt.Errorf("物品品质无效")
		}
		f.Rarity, f.RaritySet = n, true
	}
	if f.LevelMin < 0 || f.LevelMax < 0 || f.LevelMax > 0 && f.LevelMin > f.LevelMax {
		return nil, fmt.Errorf("等级范围无效")
	}
	page := atoiDefault(q.Get("page"), 1)
	if page < 1 || page > 100000 {
		return nil, fmt.Errorf("页码无效")
	}
	// 每页条数：只认界面给出的几档，别的值一律回落到 60，避免被当成翻页暴走。
	size := atoiDefault(q.Get("size"), 60)
	switch size {
	case 15, 18, 30, 35, 50, 100, 200:
	default:
		size = 60
	}
	items := []ItemEntry{}
	// 搜索词语义统一走 itemQuery（'*' 占位符、大小写不敏感、不含 '*' 时与旧行为一致）。
	query := parseItemQuery(f.Q)
	// 先收集全部命中条目的下标再分页：这样筛职业时才能把"专属装备"排到前面。
	// 索引共有 10 万级条目，存下标只要几百 KB。
	matched := make([]int, 0, 256)
	rarityCounts := map[int32]int{}
	withoutRarity := f
	withoutRarity.RaritySet = false
	for i := range s.index.items {
		item := &s.index.items[i]
		if appearance != nil {
			e, ok := s.avatarMap.lookup(item.ID)
			if !ok || !e.matchesProfile(*appearance) {
				continue
			}
			if len(item.Jobs) > 0 && appearance.AnimationJob != "" {
				allowed := false
				for _, job := range item.Jobs {
					if job == "[all]" || strings.Trim(job, "[] ") == appearance.AnimationJob {
						allowed = true
						break
					}
				}
				if !allowed {
					continue
				}
			}
			if part := q.Get("avatar_part"); part != "" && part != e.Part {
				continue
			}
			// 系统默认件用于补齐造型，不作为可发放的商城时装展示。
			if isDefaultAppearanceItem(s.index, item.ID) {
				continue
			}
		}
		if job := q.Get("job"); job != "" {
			found := false
			for _, allowed := range item.Jobs {
				if allowed == job || allowed == "[all]" {
					found = true
					break
				}
			}
			if !found {
				continue
			}
		}
		if item.ID == 0 {
			continue
		}
		if category := q.Get("category"); category != "" {
			switch category {
			case "pet":
				group := petCategory(item)
				if group == "" || q.Get("pet_type") != "" && q.Get("pet_type") != group {
					continue
				}
			case "avatar":
				if item.Kind != "avatar" && !strings.Contains(item.Path, "/avatar/") && item.Group != "时装" {
					continue
				}
			case "talisman":
				if !strings.Contains(item.Path, "/talisman/") && !strings.Contains(item.Path, "/rune/") && item.Type != "[talisman]" && item.Type != "[rune]" {
					continue
				}
			default:
				return nil, fmt.Errorf("物品类别无效")
			}
		}
		if !s.index.match(item, withoutRarity) {
			continue
		}
		if kind := q.Get("kind"); kind != "" && item.Kind != kind {
			continue
		}
		if stackType := q.Get("stack_type"); stackType != "" && (item.Kind != "stackable" || item.Type != stackType) {
			continue
		}
		if !query.matchesItem(item) {
			continue
		}
		rarityCounts[item.Rarity]++
		if !f.RaritySet || int(item.Rarity) == f.Rarity {
			matched = append(matched, i)
		}
	}
	// 品质仅统计当前分类、职业、部位和搜索范围，不复用装备的固定品质表。
	rarities := []FilterOption{}
	keys := make([]int, 0, len(rarityCounts))
	for rarity := range rarityCounts {
		keys = append(keys, int(rarity))
	}
	sort.Ints(keys)
	for _, rarity := range keys {
		key, label := strconv.Itoa(rarity), s.index.rarityLabel(int32(rarity))
		if rarity < 0 {
			key, label = "unknown", "未标注"
		}
		rarities = append(rarities, FilterOption{Key: key, Label: label, Count: rarityCounts[int32(rarity)]})
	}
	// 筛了职业就把"该职业专属"的排前面：通用装备（[all]）占了一半，
	// 不排序的话第一页全是通用装备，看起来就像职业筛选没生效。
	if job := q.Get("job"); job != "" {
		sort.SliceStable(matched, func(a, b int) bool {
			return jobSpecific(s.index.items[matched[a]], job) && !jobSpecific(s.index.items[matched[b]], job)
		})
	}
	total := len(matched)
	start := (page - 1) * size
	if start > total {
		start = total
	}
	end := start + size
	if end > total {
		end = total
	}
	for _, i := range matched[start:end] {
		item := s.index.items[i]
		item.PetCategory = petCategory(&item)
		if q.Get("category") == "pet" {
			item.TypeLabel = petCategoryLabel(item.PetCategory)
			if item.Kind == "stackable" {
				item.TypeLabel = stackableDisplayLabel(item.Type)
			} else if item.PetCategory == "equipment" {
				item.TypeLabel = map[string]string{"[artifact red]": "红色宠物装备", "[artifact blue]": "蓝色宠物装备", "[artifact green]": "绿色宠物装备"}[item.Type]
			}
		}
		if item.Kind == "equipment" {
			fame := s.itemEquipmentFame(item, "")
			item.Fame = &fame
		}
		items = append(items, item)
	}
	var previewIssues map[string]string
	// Desktop browsing must not decode every visible outfit and both actions.
	// Actual preview validates the selected outfit and reports missing resources.
	if appearance != nil && !s.resourcesOnly {
		var err error
		previewIssues, err = s.appearanceIssues(*appearance, items)
		if err != nil {
			return nil, err
		}
	}
	return map[string]any{"items": items, "total": total, "page": page, "page_size": size, "rarities": rarities, "job_specific_first": q.Get("job") != "", "preview_issues": previewIssues}, nil
}

// jobSpecific 判断一件物品是否"专属于"该职业（而非通用装备）。
func jobSpecific(item ItemEntry, job string) bool {
	for _, allowed := range item.Jobs {
		if allowed == job {
			return true
		}
	}
	return false
}
