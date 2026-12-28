package main

import (
	"context"
	"crypto/sha256"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"dfolauncher/gm/internal/servercompat/character"
	"dfolauncher/gm/internal/servercompat/quest"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"strings"
)

type questTextFile struct {
	CatalogHash  string              `json:"catalog_hash"`
	ClientSource pvf.ArchiveSnapshot `json:"client_source"`
	Texts        map[string]string   `json:"texts"`
}

var questNPCReference = regexp.MustCompile(`<npc::([0-9]+)>`)

// NPC 名称必须按当前资源的索引、定义名称字段和文本域解析，不能用任务 ID 猜名称键。
func buildQuestNPCNames(a *pvf.Archive, texts map[string]string) error {
	wanted := map[string]bool{}
	for _, text := range texts {
		for _, ref := range questNPCReference.FindAllString(text, -1) {
			wanted[ref] = true
		}
	}
	if len(wanted) == 0 {
		return nil
	}
	index, err := catalog.ReadScript(a, "list/npc.lst")
	if err != nil {
		return err
	}
	rows, err := catalog.ParseIndex(index.Cells)
	if err != nil {
		return err
	}
	names, err := avatarStringTable(a, "string/npc.uv.str")
	if err != nil {
		return err
	}
	for _, row := range rows {
		ref := fmt.Sprintf("<npc::%d>", row.ID)
		if !wanted[ref] {
			continue
		}
		definition, err := catalog.ResolveScript(a, row.Path)
		if err != nil {
			return fmt.Errorf("读取 NPC %d 定义：%w", row.ID, err)
		}
		for _, token := range gmQuestCells(definition.Cells, "[name]") {
			name := token.Text
			if token.Reference != "" {
				if !strings.HasPrefix(token.Reference, "<8::") {
					continue
				}
				name = names[nameKey(token.Reference)]
			}
			if name = strings.TrimSpace(name); name != "" {
				texts[ref] = name
				break
			}
		}
	}
	return nil
}

// 按当前任务定义中的真实引用生成展示缓存，校验绑定当前 PVF 和任务索引。
func buildQuestText(p paths, source, output string) error {
	a, err := openGMArchive(source)
	if err != nil {
		return err
	}
	data, err := gmQuestCatalog(p)
	if err != nil {
		return err
	}
	catalogHash := data.Index.SHA256
	if p.resources == nil && p.dataSource != "pvf" {
		raw, err := os.ReadFile(filepath.Join(p.configs, "quests.generated.json"))
		if err != nil {
			return err
		}
		catalogHash = fmt.Sprintf("%x", sha256.Sum256(raw))
	}
	texts, err := avatarStringTable(a, "string/quest.uv.str")
	if err != nil {
		return err
	}
	out := questTextFile{CatalogHash: catalogHash, ClientSource: a.Snapshot(), Texts: map[string]string{}}
	for _, d := range data.Quests {
		for _, tag := range []string{"[name]", "[depend message]", "[condition message]", "[solve message]"} {
			for _, t := range gmQuestCells(d.Script.Cells, tag) {
				if strings.HasPrefix(t.Reference, "<11::") && texts[nameKey(t.Reference)] != "" {
					out.Texts[t.Reference] = texts[nameKey(t.Reference)]
				}
			}
		}
	}
	if len(out.Texts) == 0 {
		return fmt.Errorf("客户端任务文本为空")
	}
	if err = buildQuestNPCNames(a, out.Texts); err != nil {
		return err
	}
	b, err := json.Marshal(out)
	if err != nil {
		return err
	}
	return os.WriteFile(output, b, 0644)
}

func gmQuestRevision(role storage.Character, states []storage.QuestState) string {
	b, _ := json.Marshal(struct {
		Account    int64
		Character  int64
		Profession byte
		Source     string
		State      json.RawMessage
		Quests     []storage.QuestState
	}{role.AccountID, role.ID, role.Profession, role.ConfigVersion, role.State, states})
	return fmt.Sprintf("%x", sha256.Sum256(b))
}

func gmQuestText(d catalog.QuestDefinition, tag string, texts map[string]string) string {
	parts := []string{}
	for _, t := range gmQuestCells(d.Script.Cells, tag) {
		value := t.Text
		if t.Reference != "" {
			value = texts[t.Reference]
		}
		if value != "" {
			parts = append(parts, value)
		}
	}
	text := strings.ReplaceAll(strings.Join(parts, "\n"), `\n`, "\n")
	return questNPCReference.ReplaceAllStringFunc(text, func(ref string) string {
		if name := texts[ref]; name != "" {
			return "【" + name + "】"
		}
		return "【NPC " + questNPCReference.FindStringSubmatch(ref)[1] + "（名称缺失）】"
	})
}

func (s *server) gmQuestList(ctx context.Context, account, id int64) (any, error) {
	role, err := s.gmRole(ctx, account, id)
	if err != nil {
		return nil, err
	}
	states, err := s.store.Quests(ctx, account, id)
	if err != nil {
		return nil, err
	}
	data, err := gmQuestCatalog(s.paths)
	if err != nil {
		return nil, err
	}
	var textFile questTextFile
	warning := ""
	raw, err := os.ReadFile(filepath.Join(filepath.Dir(s.paths.itemIndex), "quest.text.client.json"))
	if err != nil || json.Unmarshal(raw, &textFile) != nil {
		warning = "任务中文文本未就绪，缺失名称暂以任务 ID 显示。"
	} else {
		catalogHash := data.Index.SHA256
		if s.paths.resources == nil && s.paths.dataSource != "pvf" {
			catalogRaw, e := os.ReadFile(filepath.Join(s.paths.configs, "quests.generated.json"))
			if e != nil {
				return nil, e
			}
			catalogHash = fmt.Sprintf("%x", sha256.Sum256(catalogRaw))
		}
		if textFile.CatalogHash != catalogHash || textFile.ClientSource.Checksum != data.Source.Checksum {
			textFile.Texts = nil
			warning = "任务文本与目录版本不一致，请更新任务文本。"
		}
	}
	name := func(id uint32) string {
		v := gmQuestText(data.Quests[id], "[name]", textFile.Texts)
		if v == "" {
			return fmt.Sprintf("未解析名称 #%d", id)
		}
		return v
	}
	prior := map[uint32]storage.QuestState{}
	for _, q := range states {
		prior[uint32(q.ID)] = q
	}
	rows := []map[string]any{}
	for _, q := range states {
		d, exists := data.Quests[uint32(q.ID)]
		_, model, modelErr := quest.InitialProgress(d)
		editable := exists && q.Status == "accepted" && q.ConfigVersion == data.Source.SaveIdentity() && role.ConfigVersion == data.Source.SaveIdentity()
		blocked := ""
		if !exists {
			blocked = "当前目录没有此任务"
		} else if q.ConfigVersion != data.Source.SaveIdentity() || role.ConfigVersion != data.Source.SaveIdentity() {
			blocked = "任务存档与目录版本不匹配"
		} else if modelErr != nil || q.ProgressModel != model {
			blocked = "此任务进度暂不支持强制修改"
		}
		status := q.Status
		if q.Status == "accepted" && q.Progress == 0 && blocked == "" {
			status = "ready"
		}
		groups := [][]map[string]any{}
		for _, group := range d.PrerequisiteGroups {
			items := []map[string]any{}
			for _, pre := range group {
				old := prior[pre]
				items = append(items, map[string]any{"id": pre, "name": name(pre), "completed": old.Status == "completed" && old.ConfigVersion == data.Source.SaveIdentity()})
			}
			groups = append(groups, items)
		}
		rows = append(rows, map[string]any{"id": q.ID, "name": name(uint32(q.ID)), "level": d.MinimumLevel, "grade": gmQuestText(d, "[grade]", nil), "status": status, "progress": q.Progress, "description": gmQuestText(d, "[depend message]", textFile.Texts), "condition": gmQuestText(d, "[condition message]", textFile.Texts), "solve": gmQuestText(d, "[solve message]", textFile.Texts), "prerequisites": groups, "can_abandon": editable, "can_modify": editable && blocked == "", "can_trace": editable && len(groups) > 0, "blocked": blocked})
	}
	return map[string]any{"quests": rows, "revision": gmQuestRevision(role, states), "warning": warning}, nil
}

// 只追溯所选任务的前置，不完成目标任务；多条未满足的替代链不擅自选择。
func (s *server) questPrerequisitePlan(role storage.Character, states []storage.QuestState, target uint16) (mainlinePreview, error) {
	out := mainlinePreview{Quests: []uint16{}, Blocked: []uint16{}, Before: states}
	data, err := gmQuestCatalog(s.paths)
	if err != nil {
		return out, err
	}
	if data.Source.SaveIdentity() != role.ConfigVersion {
		return out, fmt.Errorf("任务目录与角色版本不匹配")
	}
	prior := map[uint32]storage.QuestState{}
	for _, q := range states {
		prior[uint32(q.ID)] = q
	}
	q := prior[uint32(target)]
	if q.Status != "accepted" || q.ConfigVersion != role.ConfigVersion {
		return out, fmt.Errorf("请选择当前角色进行中的任务")
	}
	var state character.State
	if err = json.Unmarshal(role.State, &state); err != nil {
		return out, err
	}
	professions, err := s.characterCatalog(role)
	if err != nil {
		return out, err
	}
	job := professions.Professions[role.Profession].Job
	if job == "" {
		return out, fmt.Errorf("角色职业配置缺失")
	}
	index := quest.BuildIndex(data)
	// taken 是"库里已占用"的任务：accepted 与 completed 都算（与服务端
	// available.go 的 collisionsBlocked 同口径）。版本不匹配的旧目录行不算，
	// 那不是当前分支选择。
	taken := map[uint32]bool{}
	for _, q := range states {
		if q.ConfigVersion == role.ConfigVersion && (q.Status == "accepted" || q.Status == "completed") {
			taken[uint32(q.ID)] = true
		}
	}
	visiting, done := map[uint32]bool{}, map[uint32]bool{}
	var visit func(uint32, bool) error
	visit = func(id uint32, root bool) error {
		old := prior[id]
		if old.ID != 0 && old.ConfigVersion != role.ConfigVersion {
			return fmt.Errorf("前置任务 %d 版本不匹配", id)
		}
		if done[id] || old.Status == "completed" {
			return nil
		}
		if visiting[id] {
			return fmt.Errorf("任务 %d 存在循环前置，未作修改", id)
		}
		d, ok := data.Quests[id]
		en := index.Entries[id]
		if !ok || id == 0 || id >= 65535 || len(d.Pending) > 0 || en == nil || !en.GrowUsable {
			return fmt.Errorf("任务 %d 的前置配置待核实", id)
		}
		// 与主线补完和服务端规则一致：省略职业条件代表通用任务。
		allowed := len(d.Jobs) == 0
		for _, j := range d.Jobs {
			allowed = allowed || j == "[all]" || j == job
		}
		for _, g := range en.GrowTypes {
			if g >= 0 && g != int32(state.Advancement) {
				allowed = false
			}
		}
		targetAllowed, targetUsable := gmQuestTargetAllowed(d.Script.Cells, job, state)
		if !targetUsable {
			return fmt.Errorf("任务 %d 的目标角色条件待核实", id)
		}
		if !allowed || !targetAllowed || d.MinimumLevel > uint32(state.Level) {
			return fmt.Errorf("任务 %d 不满足当前角色职业或等级条件", id)
		}
		visiting[id] = true
		// 互斥与答案门：与「一键完成主线」（mainlinePlan）同一套判据，否则两条
		// 入口对同一角色会给出互相矛盾的结论。这里只认库里已经落地的占用，
		// 不认本次访问链自己勾选的行 —— 该链是用户明确点名的，不该被自己挡住。
		if collisionsBlocked(en.Collisions, taken) {
			return fmt.Errorf("任务 %d 与已接受或已完成的分支互斥，未作修改", id)
		}
		if len(en.Answers) > 0 {
			a := en.Answers[0]
			for peer := range taken {
				pe, ok := index.Entries[peer]
				if !ok || len(pe.Answers) == 0 {
					continue
				}
				if pa := pe.Answers[0]; pa.Question == a.Question && pa.Index != a.Index {
					return fmt.Errorf("任务 %d 与已选分支（问答 %d 的第 %d 个答案）互斥，未作修改", id, a.Question, pa.Index)
				}
			}
		}
		groups := en.PrerequisiteGroups
		satisfied := len(groups) == 0
		for _, group := range groups {
			complete := true
			for _, pre := range group {
				old := prior[pre]
				if !done[pre] && (old.Status != "completed" || old.ConfigVersion != role.ConfigVersion) {
					complete = false
				}
			}
			if complete {
				satisfied = true
				break
			}
		}
		if !satisfied {
			if len(groups) != 1 {
				return fmt.Errorf("任务 %d 有多条可选前置链，请先在游戏中确定分支", id)
			}
			for _, pre := range groups[0] {
				if err := visit(pre, false); err != nil {
					return err
				}
			}
		}
		visiting[id] = false
		done[id] = true
		if !root {
			out.Quests = append(out.Quests, uint16(id))
		}
		if len(out.Quests) > 100 {
			return fmt.Errorf("前置链超过 100 个任务，请分阶段处理")
		}
		return nil
	}
	if err = visit(uint32(target), true); err != nil {
		return out, err
	}
	b, _ := json.Marshal(struct {
		Revision string
		Target   uint16
		Plan     mainlinePreview
	}{gmQuestRevision(role, states), target, out})
	out.Signature = fmt.Sprintf("%x", sha256.Sum256(b))
	return out, nil
}

func (s *server) previewQuestPrerequisites(ctx context.Context, account, id int64, target uint16) (any, error) {
	role, err := s.gmRole(ctx, account, id)
	if err != nil {
		return nil, err
	}
	states, err := s.store.Quests(ctx, account, id)
	if err != nil {
		return nil, err
	}
	return s.questPrerequisitePlan(role, states, target)
}
