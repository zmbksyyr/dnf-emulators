package main

import (
	"fmt"
	"sort"
	"strconv"
	"strings"
)

// 职业显示名：由客户端职业名表（growtype_name_<n>）推导出
// (职业大类, 转职槽, 觉醒阶段) → 名字，无需手工维护对照表。
//
// 依据（本机实测，见 names.client.json）：
//
//  1. 同一分支的各阶段名字，键是连续的：漫游枪手 30 → 枪神 31 → 掠天之翼 32；
//     刃影 400 → 斩夜 401 → 夜皇 402 → 极诣·刃影 403。
//  2. 所以「块的切分」就是键序列的断点：5,6,7 是一块（气功师），
//     10,11,12 是另一块（散打）。块首名字就是该分支的基名。
//  3. 男/女共用基名的分支（男/女神枪手都叫漫游枪手），阶段名在同一块里连着排：
//     30 漫游枪手 | 31 枪神 32 掠天之翼（男） | 33 沾血蔷薇 34 绯红玫瑰（女）。
//     所以女职业取偏移 2，块里不足 4 个阶段时退化为与男共用。
//  4. 三次觉醒名不在本块里，而是散落在后面的「极诣·/重霄·/聆风·/知源·/光启·/归元·/皓曦·/苍暮·」块，
//     直接按 "<前缀>·<基名>" 全局找即可。
const growPrefix = "growtype_name_"

// thirdAwakeningPrefixes 是客户端三次觉醒名的前缀（新职业用「职业系名」）。
var thirdAwakeningPrefixes = []string{"极诣", "重霄", "聆风", "知源", "光启", "归元", "皓曦", "苍暮", "隐夜", "千魂"}

// femaleFamilies 是 .chr 带 at 前缀的职业大类（其余为男性系或单性别）。
var femaleFamilies = map[int]bool{5: true, 7: true, 8: true, 11: true, 14: true}

// staleClassNames 把 gmProfessionNames 里已经过时的旧称映射到客户端当前用名。
// 客户端 115 已经改名（例如 圣职者 → 光职者），旧表会让基名匹配不上。
var staleClassNames = map[string]string{
	"圣职者": "光职者", "圣骑士": "光明骑士", "蓝拳圣使": "蓝拳使者", "复仇者": "惩戒者",
	"刺客": "暗星", "死灵术士": "黑夜术士", "血法师": "猩红法师", "异端审判者": "正义审判者",
}

type classNames struct {
	// table[family][slot] = [未觉醒, 一次觉醒, 二次觉醒, 三次觉醒] 名字
	table map[int][][4]string
}

// buildClassNames 从客户端名字表推导职业名表；缺数据时对应位置留空，调用方回落到基名。
func buildClassNames(names NameTable) *classNames {
	// 1. 收集 growtype_name_<n>，按键排序。
	type kv struct {
		key int
		val string
	}
	var list []kv
	for k, v := range names {
		if !strings.HasPrefix(k, growPrefix) {
			continue
		}
		n, err := strconv.Atoi(strings.TrimPrefix(k, growPrefix))
		if err != nil || v == "" || strings.HasPrefix(v, "//") {
			continue // //待定 / 未定 之类的占位不要
		}
		list = append(list, kv{n, v})
	}
	if len(list) == 0 {
		return nil
	}
	sort.Slice(list, func(i, j int) bool { return list[i].key < list[j].key })

	byKey := make(map[int]string, len(list))
	keyPos := make(map[int]int, len(list))
	var keys []int
	for i, e := range list {
		byKey[e.key] = e.val
		keys = append(keys, e.key)
		keyPos[e.key] = i
	}

	// 2. 切块：每个"家族槽基名"都是一个新分支的起点，其余键归入前一个分支。
	//
	// 注意不能用"键不连续"来切：30..39 是连续的（漫游枪手 30-34 + 枪炮师 35-39），
	// 按间隙切会把两个分支并成一块。
	baseNames := map[string]bool{}
	for _, slots := range gmProfessionNames {
		for _, s := range slots {
			baseNames[s] = true
			if now, ok := staleClassNames[s]; ok {
				baseNames[now] = true
			}
		}
	}
	type block struct {
		keys []int
		base string
	}
	var blocks []block
	var cur []int
	flush := func() {
		if len(cur) == 0 {
			return
		}
		blocks = append(blocks, block{keys: append([]int(nil), cur...), base: byKey[cur[0]]})
		cur = nil
	}
	for _, k := range keys {
		if len(cur) == 0 || baseNames[byKey[k]] {
			flush()
			cur = []int{k}
			continue
		}
		cur = append(cur, k)
	}
	flush()

	// 基名 → 块（同名取第一个；女性系按需要另找）。
	blockOf := map[string]block{}
	for _, b := range blocks {
		if _, ok := blockOf[b.base]; !ok {
			blockOf[b.base] = b
		}
	}

	cn := &classNames{table: map[int][][4]string{}}
	for family, slots := range gmProfessionNames {
		rows := make([][4]string, len(slots))
		for i, slot := range slots {
			base := slot
			if now, ok := staleClassNames[base]; ok {
				base = now
			}
			b, ok := blockOf[base]
			if !ok {
				rows[i][0] = slot // 拿不到就用旧表基名，至少不空
				continue
			}
			var out [4]string
			out[0] = base
			stages := b.keys[1:]
			off := 0
			// 只有"基名 + 男两阶段 + 女两阶段"恰好 5 键的块才说明男女阶段分列；
			// 更长的块（如流浪武士 192-199 后面还跟着别的分支的极诣名）不能偏移。
			if femaleFamilies[int(family)] && len(b.keys) == 5 {
				off = 2
			}
			if len(stages) > off {
				out[1] = byKey[stages[off]]
			}
			if len(stages) > off+1 {
				out[2] = byKey[stages[off+1]]
			}
			// 三次觉醒：先按 "<前缀>·<基名>" 全局找（最可靠），
			// 找不到才认块内第 4 个键——块里可能混进别的职业，不能无条件相信。
			for _, pre := range thirdAwakeningPrefixes {
				if v, ok := byKey[findThirdAwakening(keys, byKey, pre, base, femaleFamilies[int(family)])]; ok {
					out[3] = v
					break
				}
			}
			if out[3] == "" && len(stages) > off+2 && len(b.keys) == 4 {
				out[3] = byKey[stages[off+2]]
			}
			rows[i] = out
		}
		cn.table[int(family)] = rows
	}
	_ = keyPos
	return cn
}

// findThirdAwakening 全局找 "<前缀>·<基名>"；同名时男取先出现的、女取后出现的。
func findThirdAwakening(keys []int, byKey map[int]string, prefix, base string, female bool) int {
	want := prefix + "·" + base
	hit := -1
	for _, k := range keys {
		if byKey[k] != want {
			continue
		}
		if female {
			hit = k // 女的往后取
			continue
		}
		return k // 男的取第一个
	}
	return hit
}

// name 返回某职业在指定觉醒阶段下的显示名；查不到返回空串。
func (c *classNames) name(family, slot, awakening int) string {
	if c == nil {
		return ""
	}
	rows, ok := c.table[family]
	if !ok || slot < 0 || slot >= len(rows) {
		return ""
	}
	if awakening < 0 || awakening > 3 {
		awakening = 0
	}
	return rows[slot][awakening]
}

// classOfRoleFull 组合：优先用推导表，其次回落到基名（gmProfessionNames / growtype 表）。
func (s *server) classOfRoleFull(profession, advancement, awakening int) string {
	if n := s.classNames.name(profession, advancement, awakening); n != "" {
		return n
	}
	return s.classOfRole(profession, advancement)
}

// printClassNames 打印推导出的职业名表，便于人工核对（-class-probe）。
func (s *server) printClassNames() {
	if s.classNames == nil {
		fmt.Println("没有推导出职业名表：客户端名字表不可用")
		return
	}
	families := make([]int, 0, len(s.classNames.table))
	for f := range s.classNames.table {
		families = append(families, f)
	}
	sort.Ints(families)
	for _, f := range families {
		slots := gmProfessionNames[byte(f)]
		for i, row := range s.classNames.table[f] {
			label := row[0]
			if i < len(slots) {
				label = slots[i]
			}
			fmt.Printf("%2d/%-2d %-12s → %-12s %-12s %-12s %s\n", f, i, label, row[0], row[1], row[2], row[3])
		}
	}
}
