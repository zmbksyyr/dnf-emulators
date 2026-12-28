package savestore

// export.go 实现「导出存档」：把活存档做成一份**自洽的只读快照**写到玩家选的文件上。
//
// 做法与理由是同一件事：先 VACUUM INTO 到同目录的临时文件（源库只读、含未 checkpoint 的
// WAL），再只读复验这份临时文件，最后才用 os.Rename 顶上玩家选定的路径。这样：
//   - 失败（源库打不开、快照写不出来、复验不过）时，玩家原有的那个文件**一个字节都没动**；
//   - 成功时落地的文件一定是完整的库，不存在"导到一半"的中间态。

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// ExportOptions 是一次导出的入参。
type ExportOptions struct {
	// SavePath 是当前活动存档的库文件路径（绝对路径）。
	SavePath string
	// Dest 是玩家在「另存为」对话框里选的落点（绝对路径）。
	Dest string
	// SessionRunning 是调用方给的会话状态：只用于状态文案，导出走只读快照，
	// 开着游戏也能安全导出（服务端在写，快照取的是某一刻的一致状态）。
	SessionRunning bool
	// DB 注入用（nil = 默认 SQLite 实现）。
	DB SQLite
	// Now 注入用（nil = time.Now）。
	Now func() time.Time
}

// ExportResult 是一次导出的结论（界面直接显示）。
type ExportResult struct {
	// Path 是最终落地的文件路径。
	Path string `json:"path"`
	// Size 是快照文件的字节数。
	Size int64 `json:"size"`
	// Source 是快照的来源（当前存档），日志与界面都用它说明"这份文件是从哪来的"。
	Source string `json:"source"`
	// Backend 固定说明快照是怎么做出来的（WAL 型活库必须走这条路）。
	Backend string `json:"backend"`
}

// Export 把存档导出到 dest。
func Export(opts ExportOptions) (ExportResult, error) {
	db := opts.DB
	if db == nil {
		db = DefaultSQLite()
	}
	now := opts.Now
	if now == nil {
		now = time.Now
	}
	savePath := strings.TrimSpace(opts.SavePath)
	dest := strings.TrimSpace(opts.Dest)
	if dest == "" {
		return ExportResult{}, errors.New("未选择导出位置")
	}
	if !filepath.IsAbs(dest) {
		return ExportResult{}, fmt.Errorf("导出位置必须是绝对路径：%q", dest)
	}
	// 导到存档自己头上等于"用快照覆盖活存档"：这不是导出，而且会把服务端正在写的库换掉。
	// 界面的另存为对话框也拦不住手打路径，所以在这里再挡一次。
	if sameFile(savePath, dest) {
		return ExportResult{}, fmt.Errorf("导出位置不能是当前存档本身：%s", dest)
	}

	st, err := Describe(savePath, opts.SessionRunning, db)
	if err != nil {
		return ExportResult{}, err
	}
	if !st.Exportable() {
		return ExportResult{}, fmt.Errorf("当前存档不可导出：%s", st.Reason)
	}

	if err := os.MkdirAll(filepath.Dir(dest), 0o755); err != nil {
		return ExportResult{}, fmt.Errorf("创建导出目录失败：%w", err)
	}
	// 临时文件必须与目标**同目录**：os.Rename 只在同一个卷内是原子的。
	tmp := fmt.Sprintf("%s.%s.tmp.sqlite3", dest, now().Format("20060102150405.000000000"))

	// 先清掉可能残留的同名临时文件（上一次导出被杀进程留下的），否则 VACUUM INTO 会因为
	// "目标已存在"直接失败。
	_ = os.Remove(tmp)
	if err := db.Snapshot(savePath, tmp); err != nil {
		_ = os.Remove(tmp)
		return ExportResult{}, err
	}
	// 复验：写出来的必须是一份完整、且认得出是本项目存档的库。读的是刚写出的独立副本
	// （自洽、没有 -wal），所以这一步无论如何都不会碰活存档。
	if err := CheckCandidate(tmp, db); err != nil {
		_ = os.Remove(tmp)
		return ExportResult{}, fmt.Errorf("导出的快照复验未通过，已丢弃（当前存档未受影响）：%w", err)
	}
	info, statErr := os.Stat(tmp)
	if statErr != nil || info.Size() == 0 {
		_ = os.Remove(tmp)
		return ExportResult{}, fmt.Errorf("导出的快照没有产出可用文件：%v", statErr)
	}
	if err := replaceFile(tmp, dest); err != nil {
		_ = os.Remove(tmp)
		return ExportResult{}, err
	}
	return ExportResult{
		Path:    dest,
		Size:    info.Size(),
		Source:  savePath,
		Backend: "只读快照（VACUUM INTO，含未 checkpoint 的 WAL）",
	}, nil
}

// sameFile 报告两个路径是不是同一个文件（先比绝对路径，再比文件身份）。
func sameFile(a, b string) bool {
	if strings.TrimSpace(a) == "" || strings.TrimSpace(b) == "" {
		return false
	}
	absA, errA := filepath.Abs(a)
	absB, errB := filepath.Abs(b)
	if errA == nil && errB == nil && strings.EqualFold(filepath.Clean(absA), filepath.Clean(absB)) {
		return true
	}
	infoA, errA := os.Stat(a)
	infoB, errB := os.Stat(b)
	return errA == nil && errB == nil && os.SameFile(infoA, infoB)
}
