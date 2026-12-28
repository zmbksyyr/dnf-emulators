package modlib

// deps.go —— 批量安装 / 批量卸载的**顺序**求解。
//
// # 为什么必须有它（玩家反馈的原话）
//
// "mod 较多同时安装的时候会存在报错" —— 根因不是引擎装不上，而是**顺序**：
// 引擎的依赖硬门禁（internal/modkit/install2.go:requiresGate）要求"清单 requires 里的
// mod 必须已经在注册表里"，而批量安装原来是**按勾选顺序**逐个喂下去的。
// 于是 {A(requires B), B} 这种最常见的一对会先撞上 A：B 还没写进注册表，A 立刻被判
// 「计划被阻断：缺少依赖 mod：B」。
//
// 卸载是同一枚硬币的另一面：引擎的 findDependent 不许卸掉"还有别人依赖着"的 mod，
// 所以 {A(requires B), B} 要**先卸 A 再卸 B**，勾着原顺序去卸必然失败一次。
//
// # 求解口径
//
//   - 依赖图的边来自两份真源：库内 mod.json 的 requires（本批成员之间）与
//     注册表记录的 RequiresSnapshot（"谁依赖谁"是安装时的事实快照，清单文件没了也认）；
//   - **不做版本仲裁**：modkit 的 requires 就是一串 mod id，没有 semver 区间，
//     这一层也就不该去解版本号 —— 只回答"谁要在谁前面"；
//   - 已经装了的依赖**不再重装一遍**（引擎门禁只看注册表，重装纯属多余，还可能触发升级路径）；
//   - 缺的依赖若在库里 ⇒ 自动带进本批（并在结论里说明）；库里也没有 ⇒ 明确报
//     「库里没有、也没装」，让玩家知道要去导入，而不是对着一句英文/内部文案发懵；
//   - 成环 / 自依赖 ⇒ 报出来，绝不死循环、绝不偷偷丢掉一个 mod。

import (
	"fmt"
	"sort"
	"strings"

	"dfolauncher/internal/modkit"
)

// depPlan 是一次**批量安装**的顺序求解结果。
type depPlan struct {
	// Order 是拓扑序：**依赖排在依赖它的前面**。含自动带进来的依赖。
	Order []Mod
	// Added 是被依赖自动带进本批的 DirName（原先没勾选）。
	Added []string
	// Missing 是 DirName → 库里找不到、当前也没装的依赖 id。这些 mod 不该调引擎
	// （调了也必然被门禁挡回），直接给一句能动手的话。
	Missing map[string][]string
	// Cyclic 是卷在循环依赖里的 DirName。
	Cyclic []string
	// Notes 是给操作者看的一句话一行（自动带了谁、缺了谁）。
	Notes []string
}

// missingOf 取某个参与者缺的依赖（去重后已排序）。
func (p *depPlan) missingOf(key string) []string {
	return dedupSorted(p.Missing[key])
}

// isCyclic 报告这个 mod 是不是卷在依赖环里。
//
// 环里的每个成员都判“是”：做不到让它们内部自洽地排序，逐个去撞引擎只会得到
// 一句互相矛盾的「缺少依赖」，不如一开局就把话说清楚。
func (p *depPlan) isCyclic(key string) bool {
	for _, k := range p.Cyclic {
		if strings.EqualFold(k, key) {
			return true
		}
	}
	return false
}

// depPlan 求解一组勾选的 mod 该怎么装：**按依赖拓扑排序**，并把库里有的缺失依赖带上。
//
// 只对"尚未安装"的依赖做扩展：引擎门禁依据的是注册表，已装的依赖不会挡路，
// 再来一遍反而会走升级路径（先还原后重放），那是玩家没要求的事。
func (s *Store) depPlan(targets []Mod) (*depPlan, error) {
	plan := &depPlan{Missing: map[string][]string{}}
	installed, _ := s.installedSet()
	byID, requires, err := s.libraryIndex()
	if err != nil {
		return nil, err
	}

	// 1) 求闭包：把"库里有、但当前没装的依赖"一并拉进本批。
	picked := map[string]Mod{}
	var queue []Mod
	addPicked := func(m Mod) {
		if _, dup := picked[m.DirName]; dup {
			return
		}
		picked[m.DirName] = m
		queue = append(queue, m)
	}
	for _, m := range targets {
		addPicked(m)
	}
	for i := 0; i < len(queue); i++ {
		m := queue[i]
		for _, dep := range requires[m.DirName] {
			d := strings.TrimSpace(dep)
			if d == "" || strings.EqualFold(d, m.ID) {
				continue // 依赖自己：清单校验挡的事，这里别再计一次
			}
			if _, installedAlready := installed[strings.ToLower(d)]; installedAlready {
				continue
			}
			if dep, ok := byID[strings.ToLower(d)]; ok {
				addPicked(dep)
				continue
			}
			plan.Missing[m.DirName] = append(plan.Missing[m.DirName], d)
		}
	}

	// 2) 成员之间连边。**自动带进来的依赖也是成员** —— 它们同样要排进去
	// （它在依赖它的那个前面），漏了就没人去装它。
	// 顺序先是勾选的原序（方便对照），再把 queue 里剩下的补上；queue 的发现顺序是确定的。
	keys := make([]string, 0, len(picked))
	seen := map[string]bool{}
	for _, m := range targets {
		if m.DirName == "" || seen[m.DirName] {
			continue
		}
		seen[m.DirName] = true
		keys = append(keys, m.DirName)
	}
	for _, m := range queue {
		if m.DirName == "" || seen[m.DirName] {
			continue
		}
		seen[m.DirName] = true
		keys = append(keys, m.DirName)
	}
	before := map[string]map[string]bool{}
	// mark 记录一条"a 必须先于 b"的箭头。
	mark := func(a, b string) { // a 必须先于 b
		if a == "" || b == "" || a == b {
			return
		}
		if before[a] == nil {
			before[a] = map[string]bool{}
		}
		before[a][b] = true
	}
	for _, k := range keys {
		m := picked[k]
		for _, dep := range requires[m.DirName] {
			d := strings.ToLower(strings.TrimSpace(dep))
			if d == "" || strings.EqualFold(dep, m.ID) {
				continue
			}
			if dep, ok := byID[d]; ok {
				mark(dep.DirName, k)
			}
		}
	}

	order, cyclic := topoOrder(keys, before)
	plan.Cyclic = append(plan.Cyclic, cyclic...)
	for _, k := range order {
		if m, ok := picked[k]; ok {
			plan.Order = append(plan.Order, m)
		}
	}
	// 谁是被带进来的（原先没勾），写进结论里 —— 玩家有权知道自己多装了东西。
	chosen := map[string]bool{}
	for _, m := range targets {
		chosen[m.DirName] = true
	}
	for _, k := range order {
		if chosen[k] || picked[k].DirName == "" {
			continue
		}
		plan.Added = append(plan.Added, k)
	}
	for _, k := range plan.Added {
		m := picked[k]
		id := firstNonEmpty(m.ID, k)
		plan.Notes = append(plan.Notes,
			fmt.Sprintf("已自动带上依赖 %s（库内 %s）：勾选的 mod 依赖它，不先装上会被门禁挡回", id, k))
	}
	if len(plan.Cyclic) > 0 {
		names := make([]string, 0, len(plan.Cyclic))
		for _, k := range plan.Cyclic {
			names = append(names, firstNonEmpty(picked[k].ID, k))
		}
		plan.Notes = append(plan.Notes,
			"这些 mod 的依赖成环，没法自动排出安装顺序："+strings.Join(names, "、")+
				"——请先把依赖链断开（或只勾其中一个分批安装）")
	}
	sort.Strings(plan.Added)
	return plan, nil
}

// uninstPlan 是一次**批量卸载**的顺序求解结果。
type uninstPlan struct {
	// Order 是拓扑序：**依赖别人的先卸**（反向依赖序）。
	Order []Mod
	// Blockers 是 DirName → 依赖它的、**但没勾在本批里**的已装 mod id。
	// 引擎的 findDependent 会挡住这类卸载；在这里先算清楚，好让玩家一次明白
	// "要把谁一起勾上"，而不是卸到一个才弹一句。
	Blockers map[string][]string
}

// blockersOf 取某个参与者被谁挡着（去重后已排序）。
func (p *uninstPlan) blockersOf(key string) []string {
	return dedupSorted(p.Blockers[key])
}

// uninstPlan 求解一组勾选的 mod 该怎么卸：**被依赖的后卸**。
//
// 箭头方向与安装相反：A 依赖 B ⇒ 卸载时 A 先退场，否则卸 B 会被 findDependent 挡回。
// 图的边优先用注册表记录的 RequiresSnapshot（安装时的依赖快照，清单文件删了也认），
// 缺快照的老记录退回库内 mod.json 的 requires。
func (s *Store) uninstPlan(targets []Mod) *uninstPlan {
	plan := &uninstPlan{Blockers: map[string][]string{}}
	_, requires, err := s.libraryIndex()
	if err != nil {
		requires = nil
	}

	byKey := map[string]Mod{}
	selByID := map[string]string{} // id（小写）→ DirName
	keys := make([]string, 0, len(targets))
	for _, m := range targets {
		byKey[m.DirName] = m
		keys = append(keys, m.DirName)
		if m.ID != "" {
			selByID[strings.ToLower(m.ID)] = m.DirName
		}
	}

	before := map[string]map[string]bool{}
	mark := func(a, b string) { // a 必须先于 b
		if a == "" || b == "" || a == b {
			return
		}
		if before[a] == nil {
			before[a] = map[string]bool{}
		}
		before[a][b] = true
	}
	// 本批成员：依赖谁的，就排在谁前面。
	for _, m := range targets {
		for _, dep := range requires[m.DirName] {
			d := strings.ToLower(strings.TrimSpace(dep))
			if d == "" || strings.EqualFold(dep, m.ID) {
				continue
			}
			if to, ok := selByID[d]; ok {
				mark(m.DirName, to)
			}
		}
	}
	// 注册表里"还在装着的别人"的依赖：勾了就排它前面，没勾就是挡路的。
	if reg, rerr := modkit.LoadRegistry(s.Client); rerr == nil && reg != nil {
		for i := range reg.Mods {
			rec := reg.Mods[i]
			a := strings.ToLower(strings.TrimSpace(rec.ID))
			if a == "" {
				continue
			}
			for _, dep := range rec.RequiresSnapshot {
				d := strings.ToLower(strings.TrimSpace(dep))
				if d == "" || d == a {
					continue
				}
				to, ok := selByID[d]
				if !ok {
					continue // 被依赖的那个没勾 ⇒ 与本批无关
				}
				if from, wants := selByID[a]; wants {
					mark(from, to)
					continue
				}
				plan.Blockers[to] = append(plan.Blockers[to], rec.ID)
			}
		}
	}

	order, _ := topoOrder(keys, before)
	for _, k := range order {
		if m, ok := byKey[k]; ok {
			plan.Order = append(plan.Order, m)
		}
	}
	return plan
}

// libraryIndex 给库里每个 mod 建两张索引（一次 List 只扫一遍）。
//
//   - byID：id（小写）→ 该 id 的第一个库内条目（同 id 重复时取第一个，够做依赖解析）；
//   - requires：DirName → 清单里声明的依赖。
func (s *Store) libraryIndex() (map[string]Mod, map[string][]string, error) {
	list, _, err := s.List()
	if err != nil {
		return nil, nil, err
	}
	byID := map[string]Mod{}
	requires := map[string][]string{}
	for _, m := range list {
		if m.ID == "" {
			continue
		}
		key := strings.ToLower(m.ID)
		if _, dup := byID[key]; !dup {
			byID[key] = m
		}
		requires[m.DirName] = s.requiresOf(m.DirName)
	}
	return byID, requires, nil
}

// topoOrder 在 before 这组"a 必须先于 b"的偏序下排出一个稳定顺序。
//
// 同层之间按 key 升序挑选，保证同一批勾选每次得到的顺序一致 ——
// 界面上"点了两次安装结果不同"比慢半拍更让人怀疑人生。
//
// 返回的 cyclic 是 Kahn 跑完之后还剩下的节点：**它们卷在环里**，没有一种
// 顺序能同时满足所有箭头。调用方应当把它们报出来，而不是静默丢掉。
func topoOrder(keys []string, before map[string]map[string]bool) (order, cyclic []string) {
	member := map[string]bool{}
	for _, k := range keys {
		member[k] = true
	}
	succ := map[string][]string{}
	indeg := map[string]int{}
	for a, ys := range before {
		if !member[a] {
			continue
		}
		for y := range ys {
			if y == a || !member[y] {
				continue
			}
			succ[a] = append(succ[a], y)
			indeg[y]++
		}
	}
	left := map[string]bool{}
	for _, k := range keys {
		left[k] = true
	}
	for {
		pick := ""
		for k := range left {
			if indeg[k] > 0 {
				continue
			}
			if pick == "" || k < pick {
				pick = k
			}
		}
		if pick == "" {
			break
		}
		order = append(order, pick)
		delete(left, pick)
		for _, y := range succ[pick] {
			indeg[y]--
		}
	}
	for k := range left {
		cyclic = append(cyclic, k)
	}
	sort.Strings(cyclic)
	return order, cyclic
}

// dedupSorted 去重并升序（ EqualFold 判重，保留第一次出现的写法）。
func dedupSorted(in []string) []string {
	out := make([]string, 0, len(in))
	for _, v := range in {
		v = strings.TrimSpace(v)
		if v == "" {
			continue
		}
		dup := false
		for _, have := range out {
			if strings.EqualFold(have, v) {
				dup = true
				break
			}
		}
		if !dup {
			out = append(out, v)
		}
	}
	sort.Strings(out)
	return out
}
