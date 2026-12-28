package main

import (
	"fmt"
	"math"
	"path/filepath"
	"strconv"
	"strings"

	"dfolauncher/gm/internal/servercompat/catalog/pvf"
)

// 悬停详情卡：把一件物品的信息按"分区 + 标签/值"整理出来给前端直接渲染。
//
// 基础信息来自本机物品索引；装备优先按需读取当前客户端定义，复用独立汉化词典。
// 不将条件块与战斗专用配置混入常态属性；旧导出表与装备目录仅作无客户端路径时的回退。
// 目录模板与角色装备实例分开，未取得的品级、强化和附魔数据不补零、不推断。

// detailRow 是详情卡里的一行。
type detailRow struct {
	Label string `json:"label"`
	Value string `json:"value"`
}

// detailSection 是详情卡里的一组。
type detailSection struct {
	Title string      `json:"title"`
	Rows  []detailRow `json:"rows"`
}

// detailField 描述一个要从定义里取出来的字段。
type detailField struct {
	section string
	key     string
	label   string
}

// detailFields 是装备数值字段白名单。
// 段名全部来自 -section-survey 对 10 万件装备定义的实际扫描（不是照某一件猜的），
// 后面的数字是扫描时的出现次数，留作以后增删字段的依据。
var detailFields = []detailField{
	{"装备参数（PVF 原值）", "[equipment physical attack]", "物理攻击力"}, // 35476
	{"装备参数（PVF 原值）", "[equipment magical attack]", "魔法攻击力"},  // 35485
	{"装备参数（PVF 原值）", "[separate attack]", "独立攻击力"},           // 35716
	{"装备参数（PVF 原值）", "[add separate attack]", "附加独立攻击力"},
	{"装备参数（PVF 原值）", "[add physical defense]", "附加物理防御"},      // 13836
	{"装备参数（PVF 原值）", "[add magical defense]", "附加魔法防御"},       // 16394
	{"装备参数（PVF 原值）", "[add physical critical hit]", "附加物理暴击"}, // 3156
	{"装备参数（PVF 原值）", "[add magical critical hit]", "附加魔法暴击"},
	{"装备参数（PVF 原值）", "[add move speed]", "附加移动速度"},             // 3748
	{"装备参数（PVF 原值）", "[add cast speed]", "附加施法速度"},             // 4959
	{"装备参数（PVF 原值）", "[skill bonus rate]", "技能加成率"},            // 7711
	{"装备参数（PVF 原值）", "[MP regen speed]", "MP 恢复速度"},            // 14494
	{"装备参数（PVF 原值）", "[equipment damage rate]", "装备伤害率"},       // 3760
	{"装备参数（PVF 原值）", "[all elemental attack]", "所有属性攻击"},       // 4951
	{"装备参数（PVF 原值）", "[stuck]", "僵直"},                          // 15880
	{"装备参数（PVF 原值）", "[anti evil]", "抗魔值"},                     // 6954
	{"装备参数（PVF 原值）", "[unique option fame value]", "专属名望"},     // 7290
	{"装备参数（PVF 原值）", "[physical attack]", "物理攻击"},              // 81984
	{"装备参数（PVF 原值）", "[magical attack]", "魔法攻击"},               // 80047
	{"装备参数（PVF 原值）", "[add physical attack]", "附加物理攻击"},        // 30298
	{"装备参数（PVF 原值）", "[add magical attack]", "附加魔法攻击"},         // 32127
	{"装备参数（PVF 原值）", "[physical defense]", "物理防御"},             // 54858
	{"装备参数（PVF 原值）", "[magical defense]", "魔法防御"},              // 55748
	{"装备参数（PVF 原值）", "[equipment physical defense]", "装备物理防御"}, // 37928
	{"装备参数（PVF 原值）", "[equipment magical defense]", "装备魔法防御"},
	{"装备参数（PVF 原值）", "[HP MAX]", "HP 上限"}, // 23007
	{"装备参数（PVF 原值）", "[MP MAX]", "MP 上限"}, // 22897
	{"装备参数（PVF 原值）", "[strength]", "力量"},
	{"装备参数（PVF 原值）", "[intelligence]", "智力"},
	{"装备参数（PVF 原值）", "[vitality]", "体力"},
	{"装备参数（PVF 原值）", "[spirit]", "精神"},
	{"装备参数（PVF 原值）", "[physical critical hit]", "物理暴击"}, // 25132
	{"装备参数（PVF 原值）", "[magical critical hit]", "魔法暴击"},  // 21435
	{"装备参数（PVF 原值）", "[attack speed]", "攻击速度"},          // 31704
	{"装备参数（PVF 原值）", "[add attack speed]", "附加攻击速度"},
	{"装备参数（PVF 原值）", "[cast speed]", "施法速度"},
	{"装备参数（PVF 原值）", "[move speed]", "移动速度"},
	{"装备参数（PVF 原值）", "[hit recovery]", "硬直"},
	{"装备参数（PVF 原值）", "[jump power]", "跳跃力"},
	{"装备参数（PVF 原值）", "[equipment damage]", "装备伤害"}, // 34134
	// 注意：[appendage] 不是"附加伤害数值"，而是指向文本键 appendage_<N> 的效果引用
	// （N=32 → 额外掉落入场券、N=59 → 所受伤害 -10%，实测于中文表）。
	// 它出现在 [then] 条件块里，属于触发效果而非基础属性，所以不放进数值区。
	{"装备参数（PVF 原值）", "[fame value]", "名望"},   // 19883
	{"物品信息", "[durability]", "耐久度"},          // 68736
	{"物品信息", "[equipment duration]", "装备期限"}, // 69023
	{"物品信息", "[expiration date]", "到期时间"},    // 9845
	{"物品信息", "[usable period]", "可用期限"},      // 5340
	{"物品信息", "[part set index]", "套装索引"},     // 28366
	{"物品信息", "[item category]", "物品类别"},      // 19631
	{"物品信息", "[equipment grade]", "装备品级"},    // 10333
	{"物品信息", "[weight]", "重量"},               // 86417
	{"物品信息", "[price]", "商店价格"},              // 77399
	{"物品信息", "[add price]", "附加价格"},          // 36916
	{"物品信息", "[value]", "出售价值"},              // 93814
	{"物品信息", "[repair price]", "修理价格"},       // 70016
	{"物品信息", "[add repair price]", "附加修理价格"}, // 33911
}

// detailExtraValues 是若干"非数值"字段的原始文本（直接展示，不翻译）。
var detailExtraValues = []detailField{
	{"基础", "[attach type]", "交易属性"},
	{"基础", "[equipment type]", "装备位"},
	{"基础", "[sub type]", "子类型"},
	{"物品信息", "[move wav]", "音效"},
}

// detailExportFields 是离线导出用的字段顺序（位置即索引），必须在导出与读取两侧一致。
// 由 detailFields 顺序 + 交易属性构成；标签直接存进表里，前端不再维护第二份。
var detailExportFields = append(append([]detailField{}, detailFields...),
	detailField{"基础", "[attach type]", "交易属性"},
	// 装备效果不来自单独的某一段，而是由 formatEffects 汇总 [stat …] 系列生成，
	// 所以 key 留空；多个效果用 | 连接（效果文本里不会出现该字符）。
	detailField{"装备效果", "", "装备效果"},
	detailField{"技能加成", "", "技能加成"},
	detailField{"触发效果", "", "触发效果"})

// effectSections 是"装备效果"所在的段。实测结构：
//
//	[unique stat by condition]
//	0 `skill attack bonus rate` `%` 33      → 技能攻击力 +33%
//	[stat]
//	`dark attack` `+` 20                    → 暗属性攻击 +20
//
// 行首那个 0 是条件标志，不是数值；词条名（反引号里第一个）要去客户端字符串表查中文。
var effectSections = []string{"[stat by condition]", "[unique stat by condition]", "[stat]"}

// lineTokens 取一行里所有反引号 token。
func lineTokens(line string) []string {
	var out []string
	for {
		a := strings.Index(line, "`")
		if a < 0 {
			break
		}
		b := strings.Index(line[a+1:], "`")
		if b < 0 {
			break
		}
		out = append(out, strings.TrimSpace(line[a+1:a+1+b]))
		line = line[a+1+b+1:]
	}
	return out
}

// lastNumber 取一行里最后一个数字（支持 1.50 这种小数），取不到返回空。
func lastNumber(line string) string {
	fields := strings.FieldsFunc(line, func(r rune) bool {
		return !(r >= '0' && r <= '9') && r != '.' && r != '-'
	})
	for i := len(fields) - 1; i >= 0; i-- {
		v := strings.Trim(fields[i], ".-")
		if v == "" {
			continue
		}
		neg := strings.HasPrefix(fields[i], "-")
		if _, err := strconv.ParseFloat(v, 64); err == nil {
			if neg {
				return "-" + v
			}
			return v
		}
	}
	return ""
}

// formatEffect 把"词条 + 运算符 + 数值"拼成可读文本。
func formatEffect(label, op, value string) string {
	if op == "*" {
		return label + " ×" + value
	}
	if op == "%" {
		if strings.HasPrefix(value, "-") {
			return label + " " + value + "%"
		}
		return label + " +" + value + "%"
	}
	if op == "+" || op == "-" {
		if strings.HasPrefix(value, "-") {
			return label + " " + value
		}
		return label + " " + op + value
	}
	return strings.TrimSpace(strings.Join([]string{label, value}, " "))
}

// formatEffects 把一件装备的**顶层**效果段渲染成可读文本；labels 是词条 key → 中文。
// 只看顶层：条件块（[if]/[then]）里的同名段属于触发效果，由 formatConditionalEffects 负责，
// 两边都收会重复显示。
// 查不到中文就原样显示 key —— 不编造译文。
func formatEffects(text string, labels map[string]string) []string {
	var out []string
	seen := map[string]bool{}
	for _, section := range effectSections {
		for _, line := range topLevelSectionLines(text, section) {
			tokens := lineTokens(line)
			if len(tokens) == 0 {
				continue
			}
			value := lastNumber(line)
			if value == "" {
				continue
			}
			label := labels[tokens[0]]
			if label == "" {
				label = effectLabels[tokens[0]] // 客户端字符串表里没有，用人工对照表
			}
			if label == "" {
				label = tokens[0] // 都没有就原样显示 key，不编造译文
			}
			op := ""
			if len(tokens) > 1 {
				op = tokens[1]
			}
			effect := formatEffect(label, op, value)
			if seen[effect] {
				continue
			}
			seen[effect] = true
			out = append(out, effect)
		}
	}
	return out
}

// effectLabels 是装备效果词条 key → 中文。
//
// 为什么是人工表：实测这些 key 既不在 PVF 的 string/*.uv.str 里（英文构建与中文构建都验证过
// key 命中 0），也不在本机任何 Dump 里 —— 客户端是从 exe 的加密字符串取的，本地没有可提取来源。
// 好在规模极小：全部 10 万件装备只用到 57 个词条（见 gmbridge.exe -effect-keys），
// 维护一份对照的成本可控。**少数几条是意译，如与游戏内用词不同，改这张表重新导出即可。**
// 没收录的 key 会原样显示，不编造译文。
var effectLabels = map[string]string{
	"skill attack bonus rate":               "技能攻击力",
	"physical attack":                       "力量",
	"magical attack":                        "智力",
	"physical defense":                      "体力",
	"magical defense":                       "精神",
	"equipment physical attack":             "装备物理攻击力",
	"equipment magical attack":              "装备魔法攻击力",
	"equipment physical defense":            "装备物理防御力",
	"equipment magical defense":             "装备魔法防御力",
	"equipment physical defense rate":       "装备物理防御率",
	"equipment magical defense rate":        "装备魔法防御率",
	"attack speed":                          "攻击速度",
	"cast speed":                            "施法速度",
	"move speed":                            "移动速度",
	"x axis dash move speed":                "X 轴冲刺速度",
	"y axis move speed":                     "Y 轴移动速度",
	"physical critical hit":                 "物理暴击",
	"magical critical hit":                  "魔法暴击",
	"physical critical hit rate":            "物理暴击率",
	"magical critical hit rate":             "魔法暴击率",
	"hp max":                                "HP 上限",
	"hp regen rate":                         "HP 恢复率",
	"hp regen last rate":                    "HP 持续恢复率",
	"mp regen rate":                         "MP 恢复率",
	"skill mp cost rate":                    "技能 MP 消耗率",
	"skill cool time":                       "技能冷却时间",
	"add increase damage":                   "增加伤害",
	"add increase critical damage":          "增加暴击伤害",
	"add absolute damage":                   "增加绝对伤害",
	"all attack bonus rate":                 "所有攻击力",
	"all elemental attack":                  "所有属性强化",
	"all element attack":                    "所有属性强化",
	"all elemental resistance":              "所有属性抗性",
	"all activestatus resistance":           "所有异常状态抗性",
	"activestatus poison bonus damage rate": "中毒附加伤害率",
	"fire attack":                           "火属性强化",
	"water attack":                          "冰属性强化",
	"light attack":                          "光属性强化",
	"dark attack":                           "暗属性强化",
	"fire element":                          "火属性",
	"dark element":                          "暗属性",
	"fire resistance":                       "火属性抗性",
	"water resistance":                      "水属性抗性",
	"light resistance":                      "光属性抗性",
	"dark resistance":                       "暗属性抗性",
	"freeze resistance":                     "冰冻抗性",
	"curse resistance":                      "诅咒抗性",
	"stuck":                                 "命中修正",
	"stuck resistance":                      "回避率",
	"hit recovery":                          "硬直",
	"jump power":                            "跳跃力",
	"separate attack":                       "独立攻击力",
	"equipment damage":                      "装备伤害",
	"equipment damage rate":                 "装备伤害率",
	"equipment burn convert":                "装备灼伤转换",
	"physical damage reduce percent":        "物理伤害减免",
	"consume item rate":                     "物品消耗率",
}

// skillJobKeys 是职业 key（与前端 jobs 表一致），用来在 [skill data up] 里切分职业分组。
// [all] / [static] 这类也是方括号 token，不能只看括号判断。
var skillJobKeys = map[string]bool{
	"[swordman]": true, "[fighter]": true, "[gunner]": true, "[mage]": true,
	"[priest]": true, "[at gunner]": true, "[thief]": true, "[at fighter]": true,
	"[at mage]": true, "[demonic swordman]": true, "[creator mage]": true,
	"[at swordman]": true, "[knight]": true, "[demonic lancer]": true,
	"[at priest]": true, "[gun blader]": true, "[archer]": true,
}

// conditionLabels 是触发条件的段名 → 中文。
// 段名来自 -condition-survey 对 10 万件装备的实测统计（条件块里共 223 个段名，
// 这里收录高频且语义明确的那些），后面的数字是实测出现次数。
var conditionLabels = map[string]string{
	"[enemy exists]":                     "存在敌人",
	"[passive object not exists]":        "不存在指定召唤物",
	"[start cooltime on equip]":          "装备后冷却时间",
	"[remove object index]":              "移除指定对象",
	"[time]":                             "时间条件",  // 66769
	"[event use skill]":                  "使用技能时", // 1657
	"[cooltime]":                         "冷却时间",  // 13105
	"[attack success]":                   "攻击命中时", // 7805
	"[hit]":                              "命中",    // 980
	"[hit before damage]":                "受击前",
	"[my appendage]":                     "自身附加效果",   // 5941
	"[not my appendage]":                 "自身没有附加效果", // 6013
	"[remove appendage]":                 "移除附加效果",   // 5016
	"[check count appendage]":            "计数检查附加",   // 1073
	"[on start appendage]":               "附加效果开始时",
	"[on end appendage]":                 "附加效果结束时",
	"[probability]":                      "触发几率",   // 10332
	"[then probability]":                 "触发几率",   // 1261
	"[equipment duration]":               "持续时间",   // 69023
	"[duration]":                         "持续时间",   // 8276
	"[target]":                           "作用对象",   // 87878
	"[appendage]":                        "效果引用",   // 19014
	"[stat]":                             "属性效果",   // 11884
	"[stat by condition]":                "条件属性",   // 53007
	"[unique stat by condition]":         "专属条件属性", // 27269
	"[stat change]":                      "属性变更",   // 25929
	"[add absolute damage buff]":         "附加绝对伤害", // 3530
	"[temporary type buff]":              "临时类型增益", // 4742
	"[active status]":                    "状态异常",   // 3617
	"[restore]":                          "恢复",     // 963
	"[casting]":                          "施法中",    // 1783
	"[use command]":                      "使用指令",   // 875
	"[level]":                            "等级",
	"[grouping cooltime index]":          "冷却分组索引",
	"[cooltime group]":                   "冷却组",  // 998
	"[start cooltime]":                   "起始冷却", // 1021
	"[passive object]":                   "召唤物",  // 2860
	"[indexes]":                          "索引",   // 2190
	"[character]":                        "角色",   // 1261
	"[party count]":                      "队伍人数", // 1562
	"[add check count]":                  "计数增加", // 1478
	"[check count]":                      "计数检查",
	"[remove equip]":                     "卸下装备时",   // 1693
	"[remove skill appendage]":           "移除技能附加",  // 2214
	"[any body equipped]":                "任意部位已装备", // 1204
	"[not equipped index]":               "未装备索引",   // 986
	"[equipment upgrade]":                "装备强化",    // 1672
	"[appendage control]":                "附加效果控制",  // 919
	"[skill data up]":                    "技能加成",
	"[elemental weapon]":                 "属性赋予",
	"[add absolute defense percent]":     "绝对防御力增加率",
	"[add absolute defense]":             "绝对防御力",
	"[reduce probability at pvp module]": "PVP 触发几率降低", // 1710
	"[reduce duration to human armor at pvp module]": "PVP 对人型护甲持续时间降低", // 904
}

// mixedTokens 按出现顺序取出反引号 token 与裸词。
// [skill data up] 里职业/范围是反引号写法，但数值是裸写的（`[swordman]` 8 `[all]` …），
// 只取反引号内容会把 8 / 0 / 120 这些数字丢掉。
func mixedTokens(line string) []string {
	var out []string
	for {
		a := strings.Index(line, "`")
		if a < 0 {
			out = append(out, strings.Fields(line)...)
			break
		}
		out = append(out, strings.Fields(line[:a])...)
		b := strings.Index(line[a+1:], "`")
		if b < 0 {
			break
		}
		out = append(out, strings.TrimSpace(line[a+1:a+1+b]))
		line = line[a+1+b+1:]
	}
	return out
}

// formatSkillDataUp 渲染 [skill data up]：按职业分组，token 原样列出。
// 结构实测为「`[职业]` 数值 `[范围]` `[类型]` … 运算符 技能ID」，语义未完全确认，
// 所以只做分组与拼接（与 110 工具同样只列 token），不臆造解释；职业 key 由前端翻中文。
func formatSkillDataUp(text string) []string {
	var out []string
	for _, line := range equipmentSkillDataBlocks(text) {
		tokens := mixedTokens(line)
		if len(tokens) == 0 {
			continue
		}
		group := []string{}
		flush := func() {
			if len(group) > 1 {
				out = append(out, group[0]+"："+strings.Join(group[1:], " / "))
			}
			group = nil
		}
		for _, token := range tokens {
			if skillJobKeys[token] {
				flush()
			}
			group = append(group, token)
		}
		flush()
	}
	return out
}

// conditionValueLabels 是条件里常见取值的中文（如 `dark` 属性、`all` 全部）。
var conditionValueLabels = map[string]string{
	"dark": "暗属性", "fire": "火属性", "water": "水属性", "light": "光属性",
	"all": "全部", "myself": "自身", "passive": "召唤物",
}

// formatConditionalEffects 把 [if] … [/if] 条件与紧随其后的 [then] … [/then] 效果配对，
// 按字段汇总参数，供折叠的脚本摘要查看；完整结构仍以原始定义为准。
// appendages 是 appendage_<N> → 文本，用来把 [appendage] N 这类引用翻成可读内容。
func formatConditionalEffects(text string, labels map[string]string, appendages map[string]string) []string {
	var out, conditions, effects, values []string
	mode, section := "", ""
	label := func(name string) string {
		if translated := conditionLabels[name]; translated != "" {
			return translated
		}
		return name
	}
	appendage := func(id string) string {
		if description := strings.TrimSpace(appendages[id]); description != "" {
			return "「" + description + "」"
		}
		return "附加效果 #" + id
	}
	// 字段可能跨多行；整段收齐后再格式化，不能把每个坐标、ID 当成一次触发。
	flushField := func() {
		if section == "" || mode == "" {
			values = nil
			return
		}
		raw := strings.Join(values, " ")
		tokens := mixedTokens(raw)
		if len(tokens) == 0 {
			if mode == "if" {
				conditions = append(conditions, label(section))
			} else {
				effects = append(effects, label(section))
			}
			values = nil
			return
		}
		value := strings.Join(tokens, " ")
		if mode == "then" && (section == "[stat]" || section == "[stat by condition]" || section == "[unique stat by condition]") {
			for _, line := range values {
				parts := lineTokens(line)
				if len(parts) == 0 {
					effects = append(effects, label(section)+"（参数："+line+"）")
					continue
				}
				name := labels[parts[0]]
				if name == "" {
					name = effectLabels[parts[0]]
				}
				if name == "" {
					name = parts[0]
				}
				op := ""
				if len(parts) > 1 {
					op = parts[1]
				}
				if number := lastNumber(line); number != "" {
					effects = append(effects, formatEffect(name, op, number))
				} else {
					effects = append(effects, label(section)+"（参数："+line+"）")
				}
			}
			values = nil
			return
		}
		var description string
		switch section {
		case "[my appendage]":
			description = "自身已有" + appendage(value)
		case "[not my appendage]":
			description = "自身没有" + appendage(value)
		case "[appendage]":
			description = "添加" + appendage(value)
		case "[remove appendage]":
			description = "移除" + appendage(value)
		case "[cooltime]", "[start cooltime on equip]", "[equipment duration]":
			if ms, err := strconv.ParseFloat(tokens[0], 64); err == nil && len(tokens) == 1 && ms >= 0 {
				description = fmt.Sprintf("%s：%g 秒", label(section), ms/1000)
			}
		}
		if description == "" {
			// 未闭环的多参数字段保留完整判定值，不擅自换算概率或丢弃比较符。
			for i, token := range tokens {
				if translated := conditionValueLabels[token]; translated != "" {
					tokens[i] = translated
				}
			}
			description = label(section) + "（参数：" + strings.Join(tokens, " ") + "）"
		}
		if mode == "if" {
			conditions = append(conditions, description)
		} else {
			effects = append(effects, description)
		}
		values = nil
	}
	flushPair := func() {
		if len(effects) > 0 {
			parts := []string{}
			if len(conditions) > 0 {
				parts = append(parts, "触发条件：\n"+strings.Join(conditions, "\n"))
			}
			parts = append(parts, "执行效果：\n"+strings.Join(effects, "\n"))
			out = append(out, strings.Join(parts, "\n"))
		}
		conditions, effects = nil, nil
	}
	for _, raw := range strings.Split(text, "\n") {
		line := strings.TrimSpace(raw)
		if line == "" {
			continue
		}
		if !strings.HasPrefix(line, "[") || !strings.HasSuffix(line, "]") {
			if mode != "" && section != "" {
				values = append(values, line)
			}
			continue
		}
		flushField()
		switch line {
		case "[if]":
			flushPair()
			mode, section = "if", ""
		case "[/if]":
			mode, section = "", ""
		case "[then]":
			mode, section = "then", ""
		case "[/then]":
			flushPair()
			mode, section = "", ""
		default:
			section = line
			if strings.HasPrefix(line, "[/") {
				section = ""
			}
		}
	}
	return out
}

// detailSectionOf 按标签找回所属分区：导出表只存标签以省体积，分区在这里还原。
func detailSectionOf(label string) string {
	for _, field := range detailExportFields {
		if field.label == label {
			return field.section
		}
	}
	return "装备参数（PVF 原值）"
}

// tokenText 把字段的 token 拼成可读文本（数值取 Value，文本/反引号取 Text）。
func tokenText(tokens []pvf.Token) string {
	parts := []string{}
	for _, token := range tokens {
		switch {
		case token.Type == 2:
			parts = append(parts, strconv.FormatFloat(float64(token.Number), 'f', -1, 32))
		case token.Text != "":
			parts = append(parts, token.Text)
		case token.Reference != "":
			parts = append(parts, "未解析文本："+token.Reference)
		case token.Value != 0:
			parts = append(parts, strconv.Itoa(int(token.Value)))
		case token.Type == 0:
			parts = append(parts, "0")
		}
	}
	return strings.TrimSpace(strings.Join(parts, " "))
}

// bridgeItemDetail 组装一件物品的详情分区。
func (s *server) bridgeItemDetail(id uint32) (any, error) {
	entry, ok := s.index.Get(id)
	if !ok {
		return nil, fmt.Errorf("物品库没有 %d", id)
	}

	basic := []detailRow{{Label: "物品 ID", Value: strconv.FormatUint(uint64(entry.ID), 10)}}
	quality := strings.TrimSpace(strings.Trim(strings.Join([]string{entry.RarityLabel, entry.TypeLabel}, " · "), " ·"))
	if quality == "" {
		quality = "—"
	}
	basic = append(basic, detailRow{Label: "品质 / 类型", Value: quality})
	if entry.Level > 0 {
		basic = append(basic, detailRow{Label: "等级要求", Value: strconv.Itoa(int(entry.Level))})
	}
	if len(entry.Jobs) > 0 {
		// 职业 key 原样给出（[swordman] 这种），前端有中文对照表，避免两处各维护一份翻译。
		basic = append(basic, detailRow{Label: "适用职业", Value: strings.Join(entry.Jobs, " ")})
	}
	if entry.StackLimit > 0 {
		basic = append(basic, detailRow{Label: "单组堆叠上限", Value: strconv.FormatUint(uint64(entry.StackLimit), 10)})
	}
	sections := []detailSection{{Title: "基础", Rows: basic}}
	if (entry.Kind == "stackable" || petCategory(&entry) != "") && entry.NameSource != "" {
		sections[0].Rows = append(sections[0].Rows, detailRow{Label: "名称来源", Value: entry.NameSource})
		if entry.NameOriginal != "" && entry.NameOriginal != entry.Name {
			sections[0].Rows = append(sections[0].Rows, detailRow{Label: "原始名称", Value: entry.NameOriginal})
		}
	}
	if entry.Kind == "avatar" && s.index.avatarCatalog != nil {
		record, err := s.index.avatarCatalog.read(id)
		if err != nil {
			return nil, err
		}
		sections[0].Rows = append(sections[0].Rows, detailRow{Label: "名称来源", Value: entry.NameSource})
		if entry.NameOriginal != "" {
			sections[0].Rows = append(sections[0].Rows, detailRow{Label: "原始名称", Value: entry.NameOriginal})
		}
		if len(entry.Jobs) == 0 {
			sections[0].Rows = append(sections[0].Rows, detailRow{Label: "适用职业", Value: "定义未声明"})
		}
		if entry.Rarity < 0 {
			sections[0].Rows = append(sections[0].Rows, detailRow{Label: "品质", Value: "定义未声明"})
		}
		labels := map[string]string{"[basic explain]": "基础说明", "[detail explain]": "详细说明", "[flavor text]": "物品背景", "[attach type]": "交易属性", "[part set index]": "套装索引", "[effect part set index]": "特效套装索引"}
		for _, field := range detailFields {
			labels[field.key] = field.label
		}
		// 保留段落顺序和重复字段，不把条件块中的数值合并成基础属性。
		key := ""
		values := []pvf.Token{}
		nested := 0
		rows := []detailRow{}
		flush := func() {
			if label := labels[key]; label != "" && len(values) > 0 && nested == 0 {
				rows = append(rows, detailRow{Label: label, Value: tokenText(values)})
			}
			values = nil
		}
		for _, token := range record.Tokens {
			if token.Type == 3 && strings.HasPrefix(token.Text, "[") {
				flush()
				key = token.Text
				if key == "[if]" || key == "[then]" {
					nested++
				}
				if (key == "[/if]" || key == "[/then]") && nested > 0 {
					nested--
				}
			} else {
				values = append(values, token)
			}
		}
		flush()
		if len(rows) > 0 {
			sections = append(sections, detailSection{Title: "时装属性与说明", Rows: rows})
		}
		return map[string]any{"id": entry.ID, "name": entry.Name, "name_source": entry.NameSource, "path": entry.Path, "rarity": entry.Rarity, "rarity_label": entry.RarityLabel, "type_label": entry.TypeLabel, "stats_available": true, "sections": sections, "definition_tokens": record.Tokens, "definition_sha256": record.SHA256}, nil
	}

	grouped := map[string][]detailRow{}
	order := []string{}
	add := func(section, label, value string) {
		value = strings.TrimSpace(value)
		if value == "" {
			return
		}
		if _, seen := grouped[section]; !seen {
			order = append(order, section)
		}
		grouped[section] = append(grouped[section], detailRow{Label: label, Value: value})
	}

	fromCatalog := false
	var equipmentText string
	var awakeningSections []detailSection
	// 悬停时只读取当前物品；旧全量缓存无需重新生成，也不会继续混入战斗专用属性。
	if entry.Kind == "equipment" && s.paths.clientPVF != "" {
		archive, err := openGMArchive(s.paths.clientPVF)
		if err != nil {
			return nil, err
		}
		equipmentText, err = archive.ReadText(entry.Path)
		if err != nil {
			return nil, fmt.Errorf("读取装备详情：%w", err)
		}
		fame := s.itemEquipmentFame(entry, equipmentText)
		entry.Fame = &fame
		awakeningSections, err = equipmentAwakeningSections(archive, equipmentText)
		if err != nil {
			return nil, err
		}
		for _, field := range detailExportFields {
			if field.key != "" {
				add(field.section, field.label, strings.Join(topLevelSectionLines(equipmentText, field.key), " "))
			}
		}
		for _, effect := range formatEffects(equipmentText, nil) {
			add("装备效果", "", effect)
		}
		for _, effect := range formatSkillDataUp(equipmentText) {
			add("技能加成", "", effect)
		}
		for _, effect := range formatConditionalEffects(equipmentText, nil, loadAppendageTexts(filepath.Join(filepath.Dir(s.paths.itemText), "item.appendage.json"))) {
			add("触发效果", "", effect)
		}
		fromCatalog = true
	}
	// 无客户端路径的旧入口仍兼容已有离线导出表和装备目录。
	if !fromCatalog && s.detailMap != nil && len(s.detailMap.Items) > 0 {
		if line, ok := s.detailMap.Items[strconv.FormatUint(uint64(entry.ID), 10)]; ok && line != "" {
			parts := strings.Split(line, "|")
			for i, value := range parts {
				if i >= len(s.detailMap.Fields) {
					break
				}
				label := s.detailMap.Fields[i]
				if label == "装备效果" || label == "技能加成" || label == "触发效果" {
					// 这几项都是多条内容，导出时用换行分隔（不能用 |，那是字段分隔符），
					// 这里拆成一行一条（标签留空，前端按整行渲染）。
					for _, line := range strings.Split(value, "\n") {
						add(detailSectionOf(label), "", line)
					}
					continue
				}
				add(detailSectionOf(label), label, value)
			}
			fromCatalog = true
		}
	}
	if !fromCatalog && s.admin != nil && s.admin.Awarder.Equipment != nil {
		if definition, err := s.admin.Awarder.Equipment.Definition(entry.ID); err == nil {
			fromCatalog = true
			for _, field := range detailFields {
				add(field.section, field.label, tokenText(definition.Fields[field.key]))
			}
			for _, field := range detailExtraValues {
				add(field.section, field.label, tokenText(definition.Fields[field.key]))
			}
		}
	}
	for _, name := range order {
		// "基础"这些行（交易属性等）并进开头那一段，避免出现两个同名分区。
		if name == "基础" {
			sections[0].Rows = append(sections[0].Rows, grouped[name]...)
			continue
		}
		sections = append(sections, detailSection{Title: name, Rows: grouped[name]})
	}
	sections = append(sections, awakeningSections...)
	// 说明文本单独成分区（中文，来自中文客户端文本表的 basic_explain/detail_explain/flavor_text）。
	// 内层 PVF 是英文构建，说明文本只有英文，所以这份数据必须从中文表单独抽出来。
	if basic, detail, flavor := s.itemTexts.texts(entry.ID); basic != "" || detail != "" || flavor != "" {
		for _, pair := range []struct{ title, body string }{
			{"基础说明", basic},
			{"详细说明", detail},
			{"物品背景", flavor},
		} {
			if strings.TrimSpace(pair.body) == "" {
				continue
			}
			if pair.title == "详细说明" && strings.TrimSpace(pair.body) == strings.TrimSpace(basic) {
				continue
			}
			sections = append(sections, detailSection{Title: pair.title, Rows: []detailRow{{Value: pair.body}}})
		}
	}
	rawSections := sections
	var pvpSections []detailSection
	if entry.Kind == "equipment" {
		sections = equipmentDisplaySections(entry, rawSections, equipmentText, 0)
		pvpSections = equipmentDisplaySections(entry, rawSections, equipmentText, 1)
	}
	return map[string]any{
		"kind":            entry.Kind,
		"fame":            entry.Fame,
		"raw_sections":    rawSections,
		"definition_text": equipmentText,
		"id":              entry.ID,
		"name":            entry.Name,
		"name_en":         entry.NameEN,
		"path":            entry.Path,
		"rarity":          entry.Rarity,
		"rarity_label":    entry.RarityLabel,
		"type_label":      entry.TypeLabel,
		"stats_available": fromCatalog,
		"sections":        sections,
		"pvp_sections":    pvpSections,
	}, nil
}

// 装备目录展示模板属性，不混入某个角色的强化、品级或契约减级结果。
// 属性统一按源字段及场景计算；完整原值仍保留在 raw_sections。
func equipmentDisplaySections(entry ItemEntry, sections []detailSection, text string, scene int) []detailSection {
	values := map[string]string{}
	for _, section := range sections {
		for _, row := range section.Rows {
			if row.Label != "" {
				values[row.Label] = strings.Trim(strings.TrimSpace(row.Value), "`")
			}
		}
	}
	var overview, fame []detailRow
	add := func(rows *[]detailRow, label, value string) {
		if value != "" {
			*rows = append(*rows, detailRow{Label: label, Value: value})
		}
	}
	weaponTypes := map[string]string{
		"beamsword": "光剑", "katana": "太刀", "ssword": "短剑", "hsword": "巨剑", "club": "钝器",
		"knuckle": "手套", "gauntlet": "臂铠", "claw": "爪", "boxglove": "拳套", "tonfa": "东方棍",
		"revolver": "左轮枪", "automatic": "自动手枪", "musket": "步枪", "bowgun": "手弩", "hcannon": "手炮",
		"spear": "矛", "pole": "棍棒", "rod": "魔杖", "staff": "法杖", "broom": "扫把",
		"cross": "十字架", "rosary": "念珠", "totem": "图腾", "axe": "战斧", "scythe": "镰刀",
		"dagger": "匕首", "twinsword": "双剑", "wand": "手杖", "chakraweapon": "苦无",
	}
	typeLabel := entry.TypeLabel
	parts := strings.Split(strings.ReplaceAll(entry.Path, "\\", "/"), "/")
	if len(parts) > 1 {
		if label := weaponTypes[parts[len(parts)-2]]; label != "" && entry.Type == "[weapon]" {
			typeLabel = label
		}
	}
	add(&overview, "装备类型", typeLabel)
	add(&overview, "稀有度", entry.RarityLabel)
	if entry.Level > 0 {
		add(&overview, "等级要求", fmt.Sprintf("%d 级", entry.Level))
	}
	add(&overview, "适用职业", values["适用职业"])
	add(&overview, "交易属性", values["交易属性"])
	add(&overview, "重量", detailScaledValue(values["重量"], 1000, "kg", false))
	add(&overview, "耐久度上限", values["耐久度"])
	if entry.Fame != nil {
		if entry.Fame.Base != nil {
			add(&fame, "冒险家名望（基础）", strconv.FormatInt(*entry.Fame.Base, 10))
		} else {
			add(&fame, "冒险家名望（基础）", entry.Fame.Status)
		}
		if entry.Fame.Unique != nil {
			add(&fame, "专属词条名望", strconv.FormatInt(*entry.Fame.Unique, 10))
		}
		if entry.Fame.Additional != nil {
			add(&fame, "附加名望（已计入基础）", strconv.FormatInt(*entry.Fame.Additional, 10))
		}
	} else {
		add(&fame, "冒险家名望（基础）", values["名望"])
		add(&fame, "专属词条名望", values["专属名望"])
	}
	add(&fame, "", "装备目录展示基础名望，不含强化、增幅、附魔、融合等加工加成。")
	out := []detailSection{{Title: "穿戴信息", Rows: overview}}
	if len(fame) != 0 {
		out = append(out, detailSection{Title: "名望", Rows: fame})
	}
	out = append(out, equipmentSceneSections(text, sections, scene)...)
	out = append(out, equipmentGrowthSections(text, scene)...)
	out = append(out, equipmentSetSections(text, scene)...)
	out = append(out, equipmentSkillSections(text, scene)...)
	// 客户端说明是面向玩家的真源；脚本摘要包含内部对象及参数，保留在展开区。
	for _, title := range []string{"觉醒属性（初始）", "基础说明", "详细说明", "装备效果", "物品背景"} {
		for _, section := range sections {
			if section.Title == title {
				if title == "基础说明" {
					section.Title = "装备说明"
				}
				out = append(out, section)
			}
		}
	}
	return out
}

func detailScaledValue(value string, scale float64, unit string, signed bool) string {
	if value == "" {
		return ""
	}
	var result []string
	for _, raw := range strings.Fields(strings.ReplaceAll(value, "/", " ")) {
		number, err := strconv.ParseFloat(raw, 64)
		if err != nil || math.IsNaN(number) || math.IsInf(number, 0) {
			return value
		}
		text := strconv.FormatFloat(number/scale, 'f', -1, 64)
		if signed && number > 0 {
			text = "+" + text
		}
		result = append(result, text+unit)
	}
	return strings.Join(result, " / ")
}
