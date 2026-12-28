package modlib

import (
	"sort"
	"strconv"
	"strings"
)

// CompileGap 是一条确定结论：**这个 mod 已经装了、含要编进服务端二进制的 Go 钩子，
// 而当前那份服务端程序里没有它**。
//
// 它要堵的是玩家真正会踩的那个坑：安装回报只说"装上了"，界面「生效」列说"未生效"，
// 但没有人告诉他"点开始游戏会撞上服务端的 fail-closed 退出（mod 声明与注册不一致）"。
// 这一条把那句事实写成结构化数据，安装回报与起前闸门都读同一份，界面据此给能按的按钮。
type CompileGap struct {
	Key  string `json:"key"`
	ID   string `json:"id"`
	Name string `json:"name"`
	Note string `json:"note"`
}

// ServerBinaryCheck 是**单个** mod 的现场结论（界面按这一位决定给不给「立即编译」）。
type ServerBinaryCheck struct {
	ID string `json:"id"`
	// Verdict 取 CheckPresent / CheckMissing / CheckUnknown 之一。
	Verdict string `json:"verdict"`
	// Note 是"不在"时判据的原话，或"判不了"时的原因。界面照实显示，不自己编。
	Note string `json:"note,omitempty"`
}

// 三种结论。unknown 是刻意留着的一档：把"没判成"混进 present，就等于把没报警说成已确认没问题。
const (
	CheckPresent = "present"
	CheckMissing = "missing"
	CheckUnknown = "unknown"
)

// ServerBinaryReport 是一次"这批 mod 在当前服务端程序里有没有"的结论。
type ServerBinaryReport struct {
	// Gaps = 程序里没有的那几项（起前闸门据此拦，安装回报据此提示）。
	Gaps []CompileGap `json:"gaps,omitempty"`
	// Checks = 逐项结论，顺序与 Gaps 一样按 id 排。
	Checks []ServerBinaryCheck `json:"checks,omitempty"`
	// Note 是判据自身不可得时的说明（注册表读不到、库里找不到这一行）。
	// 它非空时"没有缺口"不能读成"已经确认程序里有它"。
	Note string `json:"note,omitempty"`
}

// ReportServerBinary 判"这些 mod 在当前服务端程序里有没有"。ids 为空 = 判全部已装且含钩子的行。
//
// 判据不在这里、也不允许在这里另发明一份：走的是 List() 里「生效」列那一条
// （markServerStale → serverBinaryProbe.stale）。两处口径分叉的实机表现就是
// "界面写着未生效、开始游戏却直接放行"。服务端二进制在**一次调用里只读一遍**（List 内缓存）。
func (s *Store) ReportServerBinary(ids []string) (ServerBinaryReport, error) {
	var rep ServerBinaryReport
	items, note, err := s.List()
	rep.Note = note
	if err != nil {
		return rep, err
	}
	want := lowerSet(ids)
	seen := map[string]bool{}
	// 没有启动器根就无从定位服务端程序：这一条**判不了**，不能说"程序里有"
	//（serverBinaryProbe.stale 在这种情况下也是直接返回 false 的）。
	canJudge := strings.TrimSpace(s.Root) != ""

	for _, item := range items {
		if !item.Installed || !item.ServerHooks || item.ID == "" {
			continue
		}
		key := strings.ToLower(item.ID)
		if len(want) > 0 && !want[key] {
			continue
		}
		seen[key] = true
		switch {
		case !canJudge:
			rep.Checks = append(rep.Checks, ServerBinaryCheck{
				ID: item.ID, Verdict: CheckUnknown,
				Note: "没有配置启动器根目录：定位不到服务端程序，这一条没判成",
			})
		case item.ServerStale:
			rep.Gaps = append(rep.Gaps, CompileGap{
				Key: item.DirName, ID: item.ID,
				Name: firstNonEmpty(item.Name, item.ID), Note: item.ServerNote,
			})
			rep.Checks = append(rep.Checks, ServerBinaryCheck{
				ID: item.ID, Verdict: CheckMissing, Note: item.ServerNote,
			})
		default:
			rep.Checks = append(rep.Checks, ServerBinaryCheck{ID: item.ID, Verdict: CheckPresent})
		}
	}
	// 请求里没被任何一行覆盖的 id：库里找不到这一行 = 没判成（默认"有"就是假绿灯）。
	for key := range want {
		if seen[key] {
			continue
		}
		id := originalID(ids, key)
		rep.Checks = append(rep.Checks, ServerBinaryCheck{
			ID: id, Verdict: CheckUnknown,
			Note: "mod 库里找不到这一项（或它不含服务端 Go 钩子）：这一条没判成",
		})
	}
	sort.Slice(rep.Gaps, func(i, j int) bool { return rep.Gaps[i].ID < rep.Gaps[j].ID })
	sort.Slice(rep.Checks, func(i, j int) bool { return rep.Checks[i].ID < rep.Checks[j].ID })
	return rep, nil
}

// lowerSet 把 id 列表归一成小写集合（注册表与包内声明的大小写历来不统一，见 installFacts）。
func lowerSet(ids []string) map[string]bool {
	if len(ids) == 0 {
		return nil
	}
	out := make(map[string]bool, len(ids))
	for _, id := range ids {
		if id = strings.ToLower(strings.TrimSpace(id)); id != "" {
			out[id] = true
		}
	}
	return out
}

// originalID 回取归一化之前的写法（结论里要显示的是玩家听得惯的那个 id）。
func originalID(ids []string, key string) string {
	for _, id := range ids {
		if strings.ToLower(strings.TrimSpace(id)) == key {
			return strings.TrimSpace(id)
		}
	}
	return key
}

// attachCompileGaps 把"这次装完之后服务端程序里缺哪几项"写进安装结果。
//
// 一次安装付一遍服务端二进制的读取钱（30 MB 级、只读一遍）是划算的：玩家装完的下一步
// 就是点开始游戏，那句"程序里没有它"必须当场说清，而不是等他吃到服务端 fail-closed 退出再回头查。
// 待判项按**安装成功的全部 id**去判，不按"清单说要不要重编"预筛 —— 判据以现场为准，
// 预筛会把清单没声明到位的那一类缺口一起藏掉。
func (s *Store) attachCompileGaps(res *OpResult) {
	ids := make([]string, 0, len(res.Steps))
	for _, step := range res.Steps {
		if step.OK && strings.TrimSpace(step.ID) != "" {
			ids = append(ids, step.ID)
		}
	}
	if len(ids) == 0 {
		return
	}
	rep, err := s.ReportServerBinary(ids)
	if err != nil {
		res.Notes = append(res.Notes, "没能确认服务端程序里有没有这些 mod（"+err.Error()+"）")
		return
	}
	res.ServerBinary = &rep
	if len(rep.Gaps) > 0 {
		res.Notes = append(res.Notes, GapSummary(rep.Gaps))
	}
}

// GapSummary 是缺口那一句话：安装回报的 Notes 与日志共用，界面不自己拼。
//
// 刻意写成"事实 + 后果"：只说"需要重新编译"是一件事务提醒，而真正的风险是
// 下一次点开始游戏时服务端直接退出。
func GapSummary(gaps []CompileGap) string {
	switch len(gaps) {
	case 0:
		return ""
	case 1:
		return "当前服务端程序里没有 " + gaps[0].ID + "（它含 Go 钩子，要编进二进制才在跑）：" +
			"现在点开始游戏，服务端会因「mod 声明与注册不一致」直接退出"
	default:
		names := make([]string, 0, len(gaps))
		for _, gap := range gaps {
			names = append(names, gap.ID)
		}
		return "当前服务端程序里没有这 " + strconv.Itoa(len(gaps)) + " 项：" + strings.Join(names, "、") +
			"（它们含 Go 钩子，要编进二进制才在跑）：现在点开始游戏，服务端会因「mod 声明与注册不一致」直接退出"
	}
}
