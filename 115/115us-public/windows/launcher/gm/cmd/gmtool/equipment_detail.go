package main

import (
	"fmt"
	"math"
	"path"
	"strconv"
	"strings"
	"sync"

	"dfolauncher/gm/internal/servercompat/catalog/pvf"
)

// 名望目录展示未加工模板；强化、附魔和融合等实例加值不能由模板推断。
type equipmentFame struct {
	Base       *int64 `json:"base,omitempty"`
	Unique     *int64 `json:"unique,omitempty"`
	Additional *int64 `json:"additional,omitempty"`
	Source     string `json:"source,omitempty"`
	Status     string `json:"status"`
}

var equipmentFameCache sync.Map
var equipmentFameTables sync.Map

func readEquipmentFameTables(archive *pvf.Archive) (map[string]map[int64]int64, error) {
	if cached, ok := equipmentFameTables.Load(archive); ok {
		return cached.(map[string]map[int64]int64), nil
	}
	text, err := archive.ReadText("etc/famevalueinfo.etc")
	if err != nil {
		return nil, fmt.Errorf("读取名望关联表：%w", err)
	}
	tables := map[string]map[int64]int64{}
	for _, part := range strings.Split(text, "[info]")[1:] {
		end := strings.Index(part, "[/info]")
		if end < 0 {
			return nil, fmt.Errorf("名望关联表缺少结束标记")
		}
		body := part[:end]
		kind := sectionToken(body, "[type]")
		tokens := strings.Fields(strings.Join(sectionLines(body, "[table]"), " "))
		if kind == "" || len(tokens)%2 != 0 {
			return nil, fmt.Errorf("名望关联表类别或数据格式无效")
		}
		values := map[int64]int64{}
		for i := 0; i < len(tokens); i += 2 {
			id, idErr := strconv.ParseInt(tokens[i], 10, 64)
			value, valueErr := strconv.ParseInt(tokens[i+1], 10, 64)
			if idErr != nil || valueErr != nil {
				return nil, fmt.Errorf("名望关联表 %s 包含无效数值", kind)
			}
			values[id] = value
		}
		tables[kind] = values
	}
	equipmentFameTables.Store(archive, tables)
	return tables, nil
}

func resolveEquipmentFame(archive *pvf.Archive, text string) (equipmentFame, error) {
	result := equipmentFame{Status: "未标注"}
	var reference string
	for _, field := range equipmentPreviewOperations(text) {
		var target **int64
		switch field.key {
		case "[fame value]":
			target = &result.Base
		case "[unique option fame value]":
			target = &result.Unique
		case "[add fame value]":
			target = &result.Additional
		case "[fame table]":
			reference = field.value
		}
		if target != nil {
			value, err := strconv.ParseInt(strings.TrimSpace(field.value), 10, 64)
			if err != nil {
				return result, fmt.Errorf("名望字段 %s 格式无效", field.key)
			}
			*target = &value
		}
	}
	// 当前客户端 1473A7AB0：正数显式名望优先，其次专属词条名望，
	// 再查类别表，最后加上 142758B10 从装备 +0x568 复制的附加名望。
	if result.Base != nil && *result.Base > 0 {
		result.Source = "装备定义"
	} else if result.Unique != nil && *result.Unique > 0 {
		value := *result.Unique
		result.Base = &value
		result.Source = "专属词条名望"
	} else if reference != "" {
		tokens := mixedTokens(reference)
		if len(tokens) != 2 {
			return result, fmt.Errorf("名望关联编号格式无效：%s", reference)
		}
		id, err := strconv.ParseInt(tokens[1], 10, 64)
		if err != nil {
			return result, fmt.Errorf("名望关联编号格式无效：%s", reference)
		}
		tables, err := readEquipmentFameTables(archive)
		if err != nil {
			return result, err
		}
		value, ok := tables[tokens[0]][id]
		if !ok {
			return result, fmt.Errorf("名望关联表缺少 %s/%d", tokens[0], id)
		}
		result.Base = &value
		result.Source = fmt.Sprintf("名望关联表 %s/%d", tokens[0], id)
	}
	if result.Base != nil {
		if result.Additional != nil {
			value := *result.Base + *result.Additional
			result.Base = &value
		}
		result.Status = "已读取"
	}
	return result, nil
}

// 分页后读取并缓存，不为搜索或翻页重新遍历十万件装备定义。
func (s *server) itemEquipmentFame(entry ItemEntry, text string) equipmentFame {
	unknown := equipmentFame{Status: "未读取"}
	if s.paths.clientPVF == "" || entry.Path == "" {
		return unknown
	}
	archive, err := openGMArchive(s.paths.clientPVF)
	if err != nil {
		unknown.Status = "读取失败"
		return unknown
	}
	key := struct {
		archive *pvf.Archive
		path    string
	}{archive, entry.Path}
	if cached, ok := equipmentFameCache.Load(key); ok {
		return cached.(equipmentFame)
	}
	if text == "" {
		text, err = archive.ReadText(entry.Path)
		if err != nil {
			unknown.Status = "读取失败"
			return unknown
		}
	}
	result, err := resolveEquipmentFame(archive, text)
	if err != nil {
		result.Base = nil
		result.Status = "名望待核对"
		result.Source = err.Error()
		return result
	}
	equipmentFameCache.Store(key, result)
	return result
}

// 展示规则按 PVF 字段定义，不按中文标签猜测。双列字段按地下城、决斗场排列。
// 当前客户端 147190E91/147190D57/147190BD0 分别读入两份攻击值；
// 14718DCE9 经 1470F35C0 对两份独立攻击力分别执行整数加法。
type equipmentPreviewField struct {
	key, add, label, group string
	scale                  float64
	unit                   string
	paired                 bool
}

var equipmentPresentationFields = []equipmentPreviewField{
	{"[equipment physical attack]", "[add equipment physical attack]", "物理攻击力", "基础属性", 1, "", true},
	{"[equipment magical attack]", "[add equipment magical attack]", "魔法攻击力", "基础属性", 1, "", true},
	{"[separate attack]", "[add separate attack]", "独立攻击力", "基础属性", 1, "", true},
	{"[equipment physical defense]", "[add equipment physical defense]", "物理防御力", "基础属性", 1, "", true},
	{"[equipment magical defense]", "[add equipment magical defense]", "魔法防御力", "基础属性", 1, "", true},
	{"[physical attack]", "[add physical attack]", "力量", "基础属性", 1, "", false},
	{"[magical attack]", "[add magical attack]", "智力", "基础属性", 1, "", false},
	{"[physical defense]", "[add physical defense]", "体力", "基础属性", 1, "", false},
	{"[magical defense]", "[add magical defense]", "精神", "基础属性", 1, "", false},
	{"[HP MAX]", "", "HP 上限", "基础属性", 1, "", false},
	{"[MP MAX]", "", "MP 上限", "基础属性", 1, "", false},
	{"[equipment damage]", "", "攻击强化", "装备效果", 10, "%", false},
	{"[skill bonus rate]", "", "技能伤害", "装备效果", 1, "%", false},
	{"[attack speed]", "[add attack speed]", "攻击速度", "装备效果", 10, "%", false},
	{"[cast speed]", "[add cast speed]", "施放速度", "装备效果", 10, "%", false},
	{"[move speed]", "[add move speed]", "移动速度", "装备效果", 10, "%", false},
	// 暴击的原值单位是 1%，与速度的 0.1% 不同。
	{"[physical critical hit]", "[add physical critical hit]", "物理暴击率", "装备效果", 1, "%", false},
	{"[magical critical hit]", "[add magical critical hit]", "魔法暴击率", "装备效果", 1, "%", false},
	{"[stuck]", "", "命中率", "装备效果", -1, "%", false},
	{"[stuck resistance]", "", "回避率", "装备效果", 10, "%", false},
	{"[fire attack]", "", "火属性强化", "属性强化", 1, "", false},
	{"[water attack]", "", "冰属性强化", "属性强化", 1, "", false},
	{"[light attack]", "", "光属性强化", "属性强化", 1, "", false},
	{"[dark attack]", "", "暗属性强化", "属性强化", 1, "", false},
	{"[all elemental attack]", "", "所有属性强化", "属性强化", 1, "", false},
	{"[fire resistance]", "", "火属性抗性", "抗性", 1, "", false},
	{"[water resistance]", "", "冰属性抗性", "抗性", 1, "", false},
	{"[light resistance]", "", "光属性抗性", "抗性", 1, "", false},
	{"[dark resistance]", "", "暗属性抗性", "抗性", 1, "", false},
	{"[all elemental resistance]", "", "所有属性抗性", "抗性", 1, "", false},
	{"[all activestatus resistance]", "", "所有异常状态抗性", "抗性", 1, "", false},
	{"[slow resistance]", "", "减速抗性", "抗性", 1, "", false},
	{"[freeze resistance]", "", "冰冻抗性", "抗性", 1, "", false},
	{"[poison resistance]", "", "中毒抗性", "抗性", 1, "", false},
	{"[stun resistance]", "", "眩晕抗性", "抗性", 1, "", false},
	{"[curse resistance]", "", "诅咒抗性", "抗性", 1, "", false},
	{"[blind resistance]", "", "失明抗性", "抗性", 1, "", false},
	{"[lightning resistance]", "", "感电抗性", "抗性", 1, "", false},
	{"[stone resistance]", "", "石化抗性", "抗性", 1, "", false},
	{"[sleep resistance]", "", "睡眠抗性", "抗性", 1, "", false},
	{"[bleeding resistance]", "", "出血抗性", "抗性", 1, "", false},
	{"[confuse resistance]", "", "混乱抗性", "抗性", 1, "", false},
	{"[hold resistance]", "", "束缚抗性", "抗性", 1, "", false},
	{"[burn resistance]", "", "灼伤抗性", "抗性", 1, "", false},
	{"[HP regen speed]", "", "HP 每分钟恢复", "其他属性", 5.0 / 3, "", false},
	{"[MP regen speed]", "", "MP 每分钟恢复", "其他属性", 1.0 / 3, "", false},
	{"[hit recovery]", "", "硬直", "其他属性", 1, "", false},
	{"[jump power]", "", "跳跃力", "其他属性", 1, "", false},
	{"[anti evil]", "", "抗魔值", "其他属性", 1, "", false},
	{"[inventory limit]", "", "负重上限", "其他属性", 1000, "kg", false},
}

func equipmentPreviewValues(value string) ([]float64, bool) {
	parts := strings.Fields(strings.ReplaceAll(value, "/", " "))
	values := make([]float64, 0, len(parts))
	for _, part := range parts {
		n, err := strconv.ParseFloat(part, 64)
		if err != nil || math.IsNaN(n) || math.IsInf(n, 0) {
			return nil, false
		}
		values = append(values, n)
	}
	return values, true
}

func (f equipmentPreviewField) format(value float64) string {
	value /= f.scale
	text := strings.TrimRight(strings.TrimRight(strconv.FormatFloat(value, 'f', 4, 64), "0"), ".")
	if value > 0 && f.unit != "" {
		text = "+" + text
	}
	return text + f.unit
}

type equipmentPreviewOperation struct {
	key, value string
}

// 技能块可重复、跨行出现；只读取单件顶层配置，不混入触发、套装和战斗专用块。
func equipmentSkillDataBlocks(text string) []string {
	lines := strings.Split(text, "\n")
	paired := map[string]bool{}
	for _, line := range lines {
		tag := strings.TrimSpace(line)
		if strings.HasPrefix(tag, "[/") && strings.HasSuffix(tag, "]") {
			paired["["+tag[2:]] = true
		}
	}
	var stack, blocks, values []string
	reading := false
	for _, line := range lines {
		tag := strings.TrimSpace(line)
		if strings.HasPrefix(tag, "[") && strings.HasSuffix(tag, "]") {
			if reading {
				blocks = append(blocks, strings.Join(values, " "))
				values, reading = nil, false
			}
			if tag == "[set ability]" && len(stack) == 0 && !paired[tag] {
				break
			}
			if strings.HasPrefix(tag, "[/") {
				if len(stack) > 0 && stack[len(stack)-1] == "["+tag[2:] {
					stack = stack[:len(stack)-1]
				}
				continue
			}
			reading = len(stack) == 0 && tag == "[skill data up]"
			if paired[tag] {
				stack = append(stack, tag)
			}
		} else if reading && tag != "" {
			values = append(values, tag)
		}
	}
	if reading {
		blocks = append(blocks, strings.Join(values, " "))
	}
	return blocks
}

func equipmentSkillSections(text string, scene int) []detailSection {
	var rows []detailRow
	unknown := false
	for _, block := range equipmentSkillDataBlocks(text) {
		tokens := mixedTokens(block)
		for len(tokens) > 0 {
			if len(tokens) < 7 || (!skillJobKeys[tokens[0]] && tokens[0] != "[all]") {
				unknown = true
				break
			}
			job, scope, offset := tokens[0], "", 2
			if job == "[all]" {
				job = "全部职业"
			}
			if tokens[1] == "[level range]" {
				if len(tokens) < 9 {
					unknown = true
					break
				}
				low, lowErr := strconv.Atoi(tokens[2])
				high, highErr := strconv.Atoi(tokens[3])
				if lowErr != nil || highErr != nil || low < 0 || high < low {
					unknown = true
					break
				}
				scope, offset = fmt.Sprintf("Lv%d～%d 技能", low, high), 4
			} else if id, err := strconv.Atoi(tokens[1]); err == nil && id >= 0 {
				scope = fmt.Sprintf("技能 #%d", id)
			} else {
				unknown = true
				break
			}
			mode, kind, index, op, raw := tokens[offset], tokens[offset+1], tokens[offset+2], tokens[offset+3], tokens[offset+4]
			tokens = tokens[offset+5:]
			if mode != "[all]" && mode != "[dungeon]" && mode != "[pvp]" {
				unknown = true
				continue
			}
			if (mode == "[dungeon]" && scene == 1) || (mode == "[pvp]" && scene == 0) {
				continue
			}
			// 通用标量只认已确认的数据类型；static/level 的下标须结合具体技能解释。
			label := map[string]string{"[skill scale data]": "范围", "[mp]": "MP 消耗", "[cooltime]": "冷却时间", "[casting time]": "施放时间"}[kind]
			value, err := strconv.ParseFloat(raw, 64)
			if label == "" || index != "0" || op != "%" || err != nil || math.IsNaN(value) || math.IsInf(value, 0) {
				unknown = true
				continue
			}
			amount := strconv.FormatFloat(value, 'f', -1, 64)
			if value >= 0 {
				amount = "+" + amount
			}
			rows = append(rows, detailRow{Value: job + " " + scope + label + " " + amount + "%"})
		}
	}
	if unknown {
		rows = append(rows, detailRow{Value: "另有技能专属参数，请结合装备说明查看；完整参数见下方“技能脚本参数”。"})
	}
	if len(rows) == 0 {
		return nil
	}
	return []detailSection{{Title: "技能加成", Rows: rows}}
}

// 保留顶层字段顺序及重复出现的加值；客户端遇到基础值会赋值，遇到 add 字段则累加。
func equipmentPreviewOperations(text string) []equipmentPreviewOperation {
	lines := strings.Split(text, "\n")
	paired := map[string]bool{}
	for _, line := range lines {
		tag := strings.TrimSpace(line)
		if strings.HasPrefix(tag, "[/") && strings.HasSuffix(tag, "]") {
			paired["["+tag[2:]] = true
		}
	}
	var stack, values []string
	var fields []equipmentPreviewOperation
	key := ""
	flush := func() {
		if key != "" && len(values) > 0 {
			fields = append(fields, equipmentPreviewOperation{key, strings.Join(values, " ")})
		}
		key, values = "", nil
	}
	for _, line := range lines {
		tag := strings.TrimSpace(line)
		if strings.HasPrefix(tag, "[") && strings.HasSuffix(tag, "]") {
			flush()
			if tag == "[set ability]" && len(stack) == 0 && !paired[tag] {
				return fields
			}
			if strings.HasPrefix(tag, "[/") {
				if len(stack) > 0 && stack[len(stack)-1] == "["+tag[2:] {
					stack = stack[:len(stack)-1]
				}
			} else if paired[tag] {
				stack = append(stack, tag)
			} else if len(stack) == 0 {
				key = tag
			}
		} else if key != "" && tag != "" {
			values = append(values, tag)
		}
	}
	flush()
	return fields
}

// 只取顶层字段，成长、决斗场覆盖和触发块不混进基础值。
func equipmentSceneSections(text string, raw []detailSection, scene int) []detailSection {
	var operations []equipmentPreviewOperation
	if text != "" {
		operations = equipmentPreviewOperations(text)
	} else {
		// 兼容离线表：按表内字段名对照，绝不依赖曾变化的列序号。
		legacy := map[string]string{}
		for _, section := range raw {
			for _, row := range section.Rows {
				for _, field := range detailFields {
					if row.Label == field.label {
						legacy[field.key] = row.Value
					}
				}
			}
		}
		for _, field := range equipmentPresentationFields {
			for _, key := range []string{field.key, field.add} {
				if value := legacy[key]; value != "" {
					operations = append(operations, equipmentPreviewOperation{key, value})
				}
			}
		}
	}
	groups := map[string][]detailRow{}
	var order []string
	for _, field := range equipmentPresentationFields {
		width := 1
		if field.paired {
			width = 2
		}
		index := 0
		if field.paired {
			index = scene
		}
		value := 0.0
		present, valid := false, true
		for _, operation := range operations {
			if operation.key != field.key && operation.key != field.add {
				continue
			}
			numbers, ok := equipmentPreviewValues(operation.value)
			// 成长数组不能当作常态属性；缺少场景数据也不使用另一个场景填充。
			if !ok || len(numbers) > width || index >= len(numbers) {
				valid = false
				break
			}
			present = true
			if operation.key == field.key {
				value = numbers[index]
			} else {
				value += numbers[index]
			}
		}
		if !present || !valid || value == 0 {
			continue
		}
		if _, found := groups[field.group]; !found {
			order = append(order, field.group)
		}
		groups[field.group] = append(groups[field.group], detailRow{Label: field.label, Value: field.format(value)})
	}
	var sections []detailSection
	for _, title := range order {
		sections = append(sections, detailSection{Title: title, Rows: groups[title]})
	}
	return sections
}

// 成长字段独立展示区间，不能将四列压成两个数，更不能使用角色等级代替装备品级。
func equipmentGrowthSections(text string, scene int) []detailSection {
	var sections []detailSection
	for _, tag := range []string{"level linear ability", "level section ability"} {
		remaining := text
		for {
			start := strings.Index(remaining, "["+tag+"]")
			if start < 0 {
				break
			}
			remaining = remaining[start+len(tag)+2:]
			end := strings.Index(remaining, "[/"+tag+"]")
			if end < 0 {
				break
			}
			body := remaining[:end]
			remaining = remaining[end+len(tag)+3:]
			header, _, _ := strings.Cut(body, "[")
			levels, valid := equipmentPreviewValues(header)
			if !valid || len(levels) == 0 {
				continue
			}
			title := fmt.Sprintf("等级区间属性（Lv%g）", levels[0])
			linear := tag == "level linear ability"
			if linear {
				if len(levels) != 2 || levels[1] < levels[0] {
					continue
				}
				title = fmt.Sprintf("成长属性（Lv%g～%g）", levels[0], levels[1])
			}
			var rows []detailRow
			for _, field := range equipmentPresentationFields {
				values, ok := equipmentPreviewValues(strings.Join(topLevelSectionLines(body, field.key), " "))
				if !ok || len(values) == 0 {
					continue
				}
				lo, hi := 0, 1
				count := 2
				if linear && field.paired {
					lo, hi, count = scene, scene+2, 4
				}
				if len(values) == count {
					rows = append(rows, detailRow{Label: field.label, Value: field.format(values[lo]) + "～" + field.format(values[hi])})
				}
			}
			if len(rows) > 0 {
				sections = append(sections, detailSection{Title: title, Rows: rows})
			}
		}
	}
	return sections
}

func equipmentSetSections(text string, scene int) []detailSection {
	_, body, found := strings.Cut(text, "\n[set ability]\n")
	if !found {
		return nil
	}
	body, _, _ = strings.Cut(body, "\n[/set ability]")
	var rows []detailRow
	for _, section := range equipmentSceneSections(body, nil, scene) {
		rows = append(rows, section.Rows...)
	}
	for _, value := range formatEffects(body, nil) {
		rows = append(rows, detailRow{Value: value})
	}
	if len(rows) == 0 {
		return nil
	}
	return []detailSection{{Title: "套装效果（满足套装条件后生效）", Rows: rows}}
}

// 115 级装备通过编号关联觉醒属性表。目录和字段来自当前客户端及同包 PVF，
// 目录模板只展示 level=0，不能用最高觉醒等级冒充新发放装备的属性。
func equipmentAwakeningSections(archive *pvf.Archive, text string) ([]detailSection, error) {
	reference := strings.Join(topLevelSectionLines(text, "[equipment awakening option]"), " ")
	if reference == "" {
		return nil, nil
	}
	ids, valid := equipmentPreviewValues(reference)
	if !valid || len(ids) != 1 || ids[0] != math.Trunc(ids[0]) {
		return nil, fmt.Errorf("装备觉醒属性编号格式无效")
	}
	list, err := archive.ReadText("etc/115lvability/equipmentawakeningoption.lst")
	if err != nil {
		return nil, fmt.Errorf("读取装备觉醒属性目录：%w", err)
	}
	tokens := mixedTokens(list)
	var source string
	for i := 0; i+1 < len(tokens); i += 2 {
		id, err := strconv.ParseFloat(tokens[i], 64)
		if err == nil && id == ids[0] {
			source = path.Join("etc/115lvability", strings.ReplaceAll(tokens[i+1], "\\", "/"))
			break
		}
	}
	if source == "" {
		return nil, fmt.Errorf("装备觉醒属性目录缺少编号 %g", ids[0])
	}
	definition, err := archive.ReadText(source)
	if err != nil {
		return nil, fmt.Errorf("读取装备觉醒属性 %g：%w", ids[0], err)
	}
	remaining := definition
	for {
		start := strings.Index(remaining, "[parameter]")
		if start < 0 {
			break
		}
		remaining = remaining[start+len("[parameter]"):]
		end := strings.Index(remaining, "[/parameter]")
		if end < 0 {
			break
		}
		body := remaining[:end]
		remaining = remaining[end+len("[/parameter]"):]
		levels, ok := equipmentPreviewValues(strings.Join(topLevelSectionLines(body, "[level]"), " "))
		if !ok || len(levels) != 1 || levels[0] != 0 {
			continue
		}
		var rows []detailRow
		for _, section := range equipmentSceneSections(body, nil, 0) {
			rows = append(rows, section.Rows...)
		}
		for _, value := range formatEffects(body, nil) {
			rows = append(rows, detailRow{Value: value})
		}
		if len(rows) > 0 {
			return []detailSection{{Title: "觉醒属性（初始）", Rows: rows}}, nil
		}
		fields := equipmentPreviewOperations(body)
		if len(fields) == 1 && fields[0].key == "[level]" {
			// 空模板是合法配置，并不代表读取失败或拥有额外属性。
			return nil, nil
		}
		return nil, fmt.Errorf("装备觉醒属性 %g 的初始字段尚未识别", ids[0])
	}
	return nil, fmt.Errorf("装备觉醒属性 %g 缺少初始等级", ids[0])
}
