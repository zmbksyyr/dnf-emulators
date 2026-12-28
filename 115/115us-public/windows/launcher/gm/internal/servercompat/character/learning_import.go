package character

import (
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"fmt"
	"path"
	"strings"
)

// 技能类型按顶层学习字段识别，避免同名说明段改变技能准入。
func sourceLearningSkillType(cells []pvf.Token) (pvf.Token, bool) {
	var byValue pvf.Token
	found := false
	for i := range cells {
		if cells[i].Type != 3 || cells[i].Text != "[type]" {
			continue
		}
		value := pvf.Token{}
		j := i + 1
		for ; j < len(cells) && cells[j].Type != 3; j++ {
			if value.Text == "" {
				value = cells[j]
			}
		}
		next := ""
		if j < len(cells) {
			next = cells[j].Text
		}
		if next == "[skill class]" {
			return value, true
		}
		if !found && (value.Text == "[active]" || value.Text == "[passive]") {
			byValue, found = value, true
		}
	}
	return byValue, found
}
func LearningFieldsFromTokens(cells []pvf.Token) map[string][]pvf.Token {
	fields := map[string][]pvf.Token{}
	if t, ok := sourceLearningSkillType(cells); ok {
		fields["[type]"] = []pvf.Token{t}
	}
	open := map[string]bool{}
	tag := ""
	seen := map[string]bool{}
	enabled := false
	variation := false
	for _, t := range cells {
		if t.Type == 3 && t.Text == "[variation point]" {
			variation = true
			enabled = false
			continue
		}
		if variation {
			if t.Type == 3 && t.Text == "[/variation point]" {
				variation = false
			} else {
				fields["[variation point]"] = append(fields["[variation point]"], t)
			}
			continue
		}
		if t.Type == 3 {
			if strings.HasPrefix(t.Text, "[/") {
				delete(open, "["+t.Text[2:])
				enabled = false
				continue
			}
			tag = t.Text
			enabled = len(open) == 0 && !seen[tag] && tag != "[type]"
			if enabled {
				seen[tag] = true
			}
			if tag == "[vp explain]" || tag == "[explain group]" || tag == "[preset info]" {
				open[tag] = true
				enabled = false
			}
			continue
		}
		if !enabled {
			continue
		}
		switch tag {
		case "[awakening maximum level]", "[awakening]", "[enable by third awakening quest]":
			fields[tag] = append(fields[tag], t)
		case "[name]", "[required level]", "[required level range]", "[maximum level]", "[growtype maximum level]", "[skill fitness growtype]", "[skill fitness second growtype]", "[pre required skill]", "[purchase cost]", "[special purchase cost]", "[feature skill type]", "[fixed level skill]", "[interval level]", "[add level per interval]", "[skill class]":
			fields[tag] = append(fields[tag], t)
		}
	}
	return fields
}

// ImportLearningCatalog 从当前职业的技能索引构建学习目录，不混入其它版本的规则。
func ImportLearningCatalog(a *pvf.Archive, professions catalog.Characters) (*LearningCatalog, error) {
	c := &LearningCatalog{Source: a.Snapshot(), index: map[byte]map[uint16]LearningDefinition{}}
	for job, profession := range professions.Professions {
		stem := strings.TrimSuffix(path.Base(profession.Path), ".chr")
		idx, err := catalog.ResolveScript(a, "skill/"+stem+"skill.lst")
		if err != nil {
			idx, err = catalog.ResolveScript(a, "skill/"+stem+".lst")
		}
		if err != nil {
			return nil, err
		}
		rows, err := catalog.ParseIndex(idx.Cells)
		if err != nil {
			return nil, err
		}
		c.index[job] = map[uint16]LearningDefinition{}
		for _, row := range rows {
			if row.ID == 0 || row.ID > 65535 {
				return nil, fmt.Errorf("职业 %d 的技能编号越界", job)
			}
			name := row.Path
			if !strings.HasPrefix(name, "skill/") {
				name = path.Join("skill", name)
			}
			script, err := catalog.ResolveScript(a, name)
			if err != nil {
				continue
			}
			d := LearningDefinition{Job: job, ID: uint16(row.ID), Path: script.Path, SHA256: script.SHA256, Fields: LearningFieldsFromTokens(script.Cells)}
			c.Rows = append(c.Rows, d)
			c.index[job][d.ID] = d
		}
	}
	if len(c.Rows) == 0 {
		return nil, fmt.Errorf("当前 PVF 技能学习目录为空")
	}
	return c, nil
}
