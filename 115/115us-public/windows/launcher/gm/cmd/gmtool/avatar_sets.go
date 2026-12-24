package main

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/json"
	"fmt"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
)

// 套装只收录来源中明确列出的组合，不按名称、物品编号或贴图编号推测。
type avatarSet struct {
	ID      string   `json:"id"`
	Name    string   `json:"name"`
	Source  string   `json:"source"`
	Box     uint32   `json:"box,omitempty"`
	Variant string   `json:"variant"`
	Job     string   `json:"job"`
	Family  string   `json:"family"`
	Items   []uint32 `json:"items"`
}

type avatarSetCatalog struct {
	Pools    map[string][]uint32 `json:"pools,omitempty"`
	Version  int                 `json:"version"`
	PVF      string              `json:"pvf"`
	Size     int64               `json:"size"`
	Modified int64               `json:"modified"`
	Sets     []avatarSet         `json:"sets"`
}

var avatarSetParts = []string{"hair", "hat", "face", "breast", "coat", "waist", "pants", "shoes", "skin", "weapon", "aurora"}

// 同一来源分组内必须是同职业、每部位唯一；缺映射及多选候选池不冒充整套。
func completeAvatarSet(entry avatarSet, ids []uint32, m *avatarMapFile) (avatarSet, bool) {
	parts := map[string]uint32{}
	for _, id := range ids {
		e, ok := m.lookup(id)
		if !ok {
			return entry, false
		}
		if entry.Job == "" && !e.Universal {
			entry.Job, entry.Family = e.Job, e.Family
		}
		if !e.Universal && (e.Job != entry.Job || e.Family != entry.Family) {
			return entry, false
		}
		if old := parts[e.Part]; old != 0 && old != id {
			return entry, false
		}
		parts[e.Part] = id
	}
	if len(parts) < 2 || len(parts) > len(avatarSetParts) {
		return entry, false
	}
	for _, part := range avatarSetParts {
		if id := parts[part]; id != 0 {
			entry.Items = append(entry.Items, id)
		}
	}
	return entry, len(entry.Items) == len(parts)
}

// [booster select category] 内的 [avatar] 为四列：模板、数量、期限类型、期限。
// 类别元组保留为方案编号，不擅自把它当成职业号或配色序号。
func avatarBoxSets(item ItemEntry, tokens []pvf.Token, m *avatarMapFile) []avatarSet {
	var out []avatarSet
	category := ""
	block := 0
	for i := 0; i < len(tokens); i++ {
		t := tokens[i]
		if t.Type != 3 {
			continue
		}
		switch t.Text {
		case "[booster select category]":
			var values []string
			for j := i + 1; j < len(tokens) && tokens[j].Type == 0; j++ {
				values = append(values, strconv.Itoa(int(tokens[j].Value)))
			}
			category = strings.Join(values, "-")
		case "[/booster select category]":
			category = ""
		case "[avatar]":
			if category == "" {
				continue
			}
			end := i + 1
			for end < len(tokens) && tokens[end].Type != 3 {
				end++
			}
			if end >= len(tokens) || tokens[end].Text != "[/avatar]" || (end-i-1)%4 != 0 {
				continue
			}
			var ids []uint32
			valid := true
			for j := i + 1; j < end; j += 4 {
				for k := 0; k < 4; k++ {
					if tokens[j+k].Type != 0 {
						valid = false
					}
				}
				if tokens[j].Value <= 0 || tokens[j+1].Value != 1 {
					valid = false
				}
				ids = append(ids, uint32(tokens[j].Value))
			}
			block++
			if valid {
				entry := avatarSet{ID: fmt.Sprintf("box:%d:%s:%d", item.ID, category, block), Box: item.ID, Source: "自选礼包", Variant: "方案 " + category}
				if set, ok := completeAvatarSet(entry, ids, m); ok {
					out = append(out, set)
				}
			}
			i = end
		}
	}
	return out
}

func avatarMarketSets(a *pvf.Archive, m *avatarMapFile) ([]avatarSet, error) {
	index, err := a.Tokens("dmarket/avatarsetlist.lst")
	if err != nil {
		return nil, err
	}
	domains, err := a.Tokens("list/n_string.lst")
	if err != nil {
		return nil, err
	}
	paths := map[string]string{}
	for i := 0; i+1 < len(domains); i += 2 {
		if domains[i].Type == 0 && domains[i+1].Type == 6 {
			paths[strconv.Itoa(int(domains[i].Value))] = strings.ToLower(domains[i+1].Text)
		}
	}
	nameText := func(t pvf.Token) (string, error) {
		if t.Reference == "" {
			return t.Text, nil
		}
		domain, _, _ := strings.Cut(strings.Trim(t.Reference, "<>"), "::")
		path := paths[domain]
		if path == "" {
			return "", fmt.Errorf("套装名称文本域不存在：%s", t.Reference)
		}
		table, err := clientStringTable(a, path)
		if err != nil {
			return "", err
		}
		return table[nameKey(t.Reference)], nil
	}
	var sets []avatarSet
	partTags := map[string]string{"[hat]": "hat", "[hair]": "hair", "[face]": "face", "[neck]": "breast", "[coat]": "coat", "[pants]": "pants", "[belt]": "waist", "[shoes]": "shoes", "[skin]": "skin"}
	for n := 0; n+1 < len(index); n += 2 {
		if index[n].Type != 0 || index[n+1].Type != 6 {
			return nil, fmt.Errorf("商城套装索引格式无效")
		}
		job := index[n].Value
		tokens, err := a.Tokens(strings.ToLower(index[n+1].Text))
		if err != nil {
			return nil, err
		}
		group, setID, variant := int32(-1), int32(-1), int32(-1)
		name, inType, valid := "", false, true
		var ids []uint32
		for i := 0; i < len(tokens); {
			if tokens[i].Type != 3 {
				i++
				continue
			}
			tag := tokens[i].Text
			end := i + 1
			for end < len(tokens) && tokens[end].Type != 3 {
				end++
			}
			values := tokens[i+1 : end]
			number := int32(-1)
			if len(values) == 1 && values[0].Type == 0 {
				number = values[0].Value
			}
			switch tag {
			case "[group]":
				group = -1
			case "[group index]":
				group = number
			case "[set]":
				setID, name = -1, ""
			case "[set index]":
				setID = number
			case "[set name]":
				if len(values) == 1 {
					name, err = nameText(values[0])
					if err != nil {
						return nil, err
					}
				}
			case "[type]":
				inType, valid, variant, ids = true, true, -1, nil
			case "[type index]":
				variant = number
			case "[/type]":
				if inType && valid && group >= 0 && setID >= 0 && variant >= 0 {
					entry := avatarSet{ID: fmt.Sprintf("market:%d:%d:%d:%d", job, group, setID, variant), Name: name, Source: fmt.Sprintf("商城 · G%d/S%d/T%d", group, setID, variant), Variant: fmt.Sprintf("配色 %d", variant)}
					if entry.Name == "" {
						entry.Name = fmt.Sprintf("商城套装 %d-%d-%d", job, group, setID)
					}
					if set, ok := completeAvatarSet(entry, ids, m); ok {
						sets = append(sets, set)
					}
				}
				inType = false
			default:
				if part := partTags[tag]; part != "" && inType {
					// 当前商城部位记录为三列，最后一列为时装模板。
					if len(values) != 3 || values[0].Type != 0 || values[1].Type != 0 || values[2].Type != 0 {
						valid = false
						break
					}
					id := values[2].Value
					if id <= 0 {
						break
					}
					e, ok := m.lookup(uint32(id))
					if !ok || e.Part != part {
						valid = false
						break
					}
					ids = append(ids, uint32(id))
				}
			}
			i = end
		}
	}
	return sets, nil
}

// A selection pool may contain many choices for one slot. Preserve its source
// membership for exclusions even when it cannot be displayed as one outfit.
func avatarBoxPool(tokens []pvf.Token) []uint32 {
	seen := map[uint32]bool{}
	var ids []uint32
	inCategory := false
	for i := 0; i < len(tokens); i++ {
		if tokens[i].Type != 3 {
			continue
		}
		switch tokens[i].Text {
		case "[booster select category]":
			inCategory = true
		case "[/booster select category]":
			inCategory = false
		case "[avatar]":
			if !inCategory {
				continue
			}
			end := i + 1
			for end < len(tokens) && tokens[end].Type != 3 {
				end++
			}
			if end >= len(tokens) || tokens[end].Text != "[/avatar]" || (end-i-1)%4 != 0 {
				continue
			}
			for j := i + 1; j < end; j += 4 {
				valid := true
				for k := 0; k < 4; k++ {
					if tokens[j+k].Type != 0 {
						valid = false
					}
				}
				id := uint32(tokens[j].Value)
				if valid && tokens[j].Value > 0 && !seen[id] {
					seen[id] = true
					ids = append(ids, id)
				}
			}
			i = end
		}
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	return ids
}

// 缓存随当前客户端资源目录管理，仅保存编号与来源，不保留图像或全量脚本。
func loadAvatarSets(p paths) (*avatarSetCatalog, error) {
	sourcePath, err := filepath.Abs(p.clientPVF)
	if err != nil {
		return nil, err
	}
	p.clientPVF = sourcePath
	st, err := os.Stat(p.clientPVF)
	if err != nil {
		return nil, err
	}
	cachePath := filepath.Join(filepath.Dir(p.itemIndex), "avatar.sets.json")
	var result avatarSetCatalog
	if b, e := os.ReadFile(cachePath); e == nil && json.Unmarshal(b, &result) == nil && result.Version == 4 && result.PVF == p.clientPVF && result.Size == st.Size() && result.Modified == st.ModTime().UnixNano() {
		return &result, nil
	}
	fmt.Fprintln(os.Stderr, "GM_PROGRESS: 正在整理时装套装与单件关联…")
	a, err := openGMArchive(p.clientPVF)
	if err != nil {
		return nil, err
	}
	m, err := loadCurrentAvatarMap(p)
	if err != nil {
		return nil, err
	}
	if m == nil {
		return nil, fmt.Errorf("缺少时装外观目录")
	}
	idx := &ItemIndex{byID: map[uint32]int{}}
	if err = idx.loadItemsIndexFile(p.itemIndex, nil); err != nil {
		return nil, err
	}
	market, err := avatarMarketSets(a, m)
	if err != nil {
		return nil, fmt.Errorf("读取商城套装：%w", err)
	}
	result = avatarSetCatalog{Version: 4, PVF: p.clientPVF, Size: st.Size(), Modified: st.ModTime().UnixNano(), Sets: market, Pools: map[string][]uint32{}}
	for _, item := range idx.items {
		if item.Kind != "stackable" || item.Type != "[booster selection]" {
			continue
		}
		tokens, e := a.Tokens(item.Path)
		if e != nil {
			return nil, fmt.Errorf("读取时装礼包 %d：%w", item.ID, e)
		}
		result.Sets = append(result.Sets, avatarBoxSets(item, tokens, m)...)
		if ids := avatarBoxPool(tokens); len(ids) > 0 {
			result.Pools[fmt.Sprintf("box:%d", item.ID)] = ids
		}
	}
	sort.Slice(result.Sets, func(i, j int) bool { return result.Sets[i].ID < result.Sets[j].ID })
	b, err := json.Marshal(result)
	if err != nil {
		return nil, err
	}
	f, err := os.CreateTemp(filepath.Dir(cachePath), "avatar-sets-*.tmp")
	if err != nil {
		return nil, err
	}
	temp := f.Name()
	defer os.Remove(temp)
	_, err = f.Write(b)
	closeErr := f.Close()
	if err != nil {
		return nil, err
	}
	if closeErr != nil {
		return nil, closeErr
	}
	if err = os.Rename(temp, cachePath); err != nil {
		return nil, err
	}
	return &result, nil
}

type avatarSetPiece struct {
	ID   uint32 `json:"id"`
	Name string `json:"name"`
	Part string `json:"part"`
	Type string `json:"type"`
}

type avatarSetView struct {
	ID     string           `json:"id"`
	Name   string           `json:"name"`
	Source string           `json:"source"`
	Icon   uint32           `json:"icon"`
	Items  []avatarSetPiece `json:"items"`
}

func (s *server) bridgeAvatarSets(q url.Values, profile appearanceProfile) (any, error) {
	if s.avatarSets == nil {
		var err error
		s.avatarSets, err = loadAvatarSets(s.paths)
		if err != nil {
			return nil, err
		}
	}
	page := atoiDefault(q.Get("page"), 1)
	if page < 1 || page > 100000 {
		return nil, fmt.Errorf("页码无效")
	}
	var member uint64
	if q.Get("avatar_member") != "" {
		var err error
		member, err = strconv.ParseUint(q.Get("avatar_member"), 10, 32)
		if err != nil || member == 0 {
			return nil, fmt.Errorf("关联时装编号无效")
		}
	}
	// 与物品搜索同一套语义：'*' 占位符（两端锚定）、大小写不敏感、无 '*' 时仍是子串。
	query := parseItemQuery(q.Get("q"))
	rows := []avatarSetView{}
	for _, set := range s.avatarSets.Sets {
		if set.Job != "" && (set.Job != profile.Job || set.Family != profile.Family) {
			continue
		}
		view := avatarSetView{ID: set.ID, Name: set.Name, Source: set.Source, Icon: set.Box}
		if box, ok := s.index.Get(set.Box); ok {
			view.Name = box.Name
		}
		if view.Name == "" {
			view.Name = fmt.Sprintf("时装礼包 #%d", set.Box)
		}
		view.Name += " · " + set.Variant
		if set.Box != 0 {
			view.Source += fmt.Sprintf(" #%d", set.Box)
		}
		contains, allowed := member == 0, true
		for _, id := range set.Items {
			item, ok := s.index.Get(id)
			e, mapped := s.avatarMap.lookup(id)
			if !ok || !mapped {
				allowed = false
				break
			}
			if uint64(id) == member {
				contains = true
			}
			if len(item.Jobs) > 0 {
				jobOK := false
				for _, job := range item.Jobs {
					if job == "[all]" || strings.Trim(job, "[] ") == profile.AnimationJob {
						jobOK = true
						break
					}
				}
				if !jobOK {
					allowed = false
					break
				}
			}
			view.Items = append(view.Items, avatarSetPiece{ID: id, Name: item.Name, Part: e.Part, Type: avatarPartLabels["["+e.Part+" avatar]"]})
		}
		if !contains || !allowed || !query.matchesText(view.Name, view.Source) {
			continue
		}
		if view.Icon == 0 {
			view.Icon = set.Items[0]
		}
		rows = append(rows, view)
	}
	sort.Slice(rows, func(i, j int) bool {
		if rows[i].Name == rows[j].Name {
			return rows[i].ID < rows[j].ID
		}
		return rows[i].Name < rows[j].Name
	})
	total := len(rows)
	start := min((page-1)*18, total)
	return map[string]any{"sets": rows[start:min(start+18, total)], "total": total, "page": page, "page_size": 18}, nil
}
