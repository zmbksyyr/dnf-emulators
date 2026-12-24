package update

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/config"
)

// FollowState 记录"跟随上游"的同步基线（server 运行时目录，不入库）。
type FollowState struct {
	Endpoint    string `json:"endpoint"`
	Branch      string `json:"branch"`
	BaselineSHA string `json:"baseline_sha"` // 已同步到的上游提交
	BaselineAt  string `json:"baseline_at"`
	LastVersion string `json:"last_version"` // 短 SHA（界面显示用）
	LastApplyAt string `json:"last_apply_at"`
}

// StatePath 返回状态文件路径。
func StatePath(root string) string {
	return filepath.Join(root, "server", "work", "dfo-lan", "runtime", "update-state.json")
}

// LoadState 读取基线状态；文件不存在时返回零值（不算错误）。
func LoadState(root string) (FollowState, error) {
	var st FollowState
	if strings.TrimSpace(root) == "" {
		return st, nil
	}
	data, err := os.ReadFile(StatePath(root))
	if err != nil {
		if os.IsNotExist(err) {
			return st, nil
		}
		return st, err
	}
	if err := json.Unmarshal(config.TrimBOM(data), &st); err != nil {
		return FollowState{}, err
	}
	return st, nil
}

// stateMu 串行化状态文件的"读 → 改 → 写"。两个写者（更新流程与「以此为起点」）在 main.go 里
// 用的是**两个独立**的原子标志，彼此不互斥，交错的读改写会让后写的整份覆盖先写的。
var stateMu sync.Mutex

// SaveState 写入状态文件（自动创建目录 + 原子替换）。
func SaveState(root string, st FollowState) error {
	stateMu.Lock()
	defer stateMu.Unlock()
	return saveStateLocked(root, st)
}

// saveStateLocked 在已持有 stateMu 时写盘。
//
// 原子替换是必须的：这一步发生在 Apply 之后（刚下载完几十上百 MB，正是崩溃/断电概率最高的时候），
// 而半个 JSON 会让下次 LoadState **解析失败**，调用方又把错误吞掉 —— 表现成"没有基线"：
// 界面提示重新建立基线，而「以此为起点」会在不下载任何东西的情况下把上游 tip 记成基线，
// 本地于是被永久误判为"已同步"（审计里用截断的状态文件复现过：Check 返回 NoBaseline 且无错误）。
func saveStateLocked(root string, st FollowState) error {
	p := StatePath(root)
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		return err
	}
	data, err := json.MarshalIndent(st, "", "  ")
	if err != nil {
		return err
	}
	data = append(data, '\n')
	tmp := p + ".tmp"
	if err := os.WriteFile(tmp, data, 0o644); err != nil {
		return err
	}
	if err := os.Rename(tmp, p); err != nil {
		_ = os.Remove(tmp)
		return os.WriteFile(p, data, 0o644) // 目标被占（编辑器/杀软）时退回直接覆盖
	}
	return nil
}

// SetBaseline 记录新的同步基线（同步成功后调用）。
func SetBaseline(root, endpoint, branch, sha string) error {
	stateMu.Lock()
	defer stateMu.Unlock()
	now := time.Now().Format(time.RFC3339)
	st, _ := LoadState(root)
	st.Endpoint = endpoint
	st.Branch = branch
	st.BaselineSHA = sha
	st.BaselineAt = now
	st.LastApplyAt = now
	if len(sha) >= 8 {
		st.LastVersion = sha[:8]
	} else {
		st.LastVersion = sha
	}
	return saveStateLocked(root, st)
}

// sameSource 判断已有基线是否还能用于当前源（不能用则视为无基线，需重新建立）。
//
// 只比 endpoint，**不比 ref 名**：基线记的是"本地这份源码对应上游哪个提交"，与"当前跟随哪个
// ref"无关。而切换版本恰恰会改 ref 名（Release 通道跟随的是标签，回退/同步时目标也会变），
// 按名字比会把每一次换版本都变成"换了更新源 → 请重新建立基线"；玩家照着点「以此为起点」后，
// 启动器会在**不下载任何东西**的情况下把新 ref 的 tip 记成基线 —— 本地明明还是 main 的内容，
// 却被判定成"已同步到该版本"，此后删除与二进制回退永远不会发生，版本切换永远做不成
// （2026-10-04 审计复现）。
//
// 换**仓库**（endpoint 不同）时仍然要求重新建立基线：不同仓库的 SHA 不可比。
//
// 2026-10-07 起这里**只比地址字符串**（忽略大小写与结尾斜杠）：以前有一条"同一个仓库改名
// （GitHub 镜像旧名 → 新名）时基线仍可比"的例外（config.SameUpdateRepo），但现在唯一的源是
// gitgud.io/fuckworld/115，那条例外指向的两个 GitHub 地址都已被业主列为"要删除的其它源"，
// 而换站（GitHub → GitLab）本来就是换仓库、SHA 不可比。留着那条桥接只会让"换了源还以为有
// 基线"，把落后的本地源码记成"已同步"。
func sameSource(st FollowState, endpoint, _ string) bool {
	if strings.TrimSpace(st.BaselineSHA) == "" {
		return false
	}
	return strings.EqualFold(strings.TrimRight(strings.TrimSpace(st.Endpoint), "/"),
		strings.TrimRight(strings.TrimSpace(endpoint), "/"))
}
