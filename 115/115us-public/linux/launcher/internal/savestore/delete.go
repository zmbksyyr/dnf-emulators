package savestore

// delete.go 实现「删除存档」。
//
// 边界（写在最前面，因为它决定了下面每一处的取舍）：
//
//   - **删除不是 unlink，而是"先备份、再移除"**：删除前必须用与导出同一条只读快照
//     （mode=ro + VACUUM INTO）把当前存档留一份，并**验证这份备份能打开、完整性自检通过**，
//     才允许动活存档。快照做不出来或验不过 ⇒ 中止删除并说清原因 —— 绝不可能出现
//     "唯一一份存档被删掉、也没有备份"的局面。
//   - **游戏在跑就绝不删**：服务端握着库与 WAL，从底下删文件会让它把缓存写回一个不存在的
//     库上（Windows 上删除会直接失败并留下半个状态）。规矩与导入共用 CheckIdle。
//   - **必须显式确认**：RPC 要求 confirm=true，缺了/为假一律拒绝。界面那一侧还有一次
//     二次确认（见 app.js），两层都要 —— 后端这一层是"误调用/脚本调用"的兜底。
//   - 本功能**不是**不可逆的硬删除：备份留着，玩家随时能把备份导回来（`store.import`）。
//     真要"连备份一起抹掉"，那是另一个明确标注的选项，不在这里做。

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// DeleteOptions 是一次删除的入参。
type DeleteOptions struct {
	// SavePath 是当前活动存档的库文件路径（绝对路径）。
	SavePath string
	// Confirm 是**后端侧的二次确认**：为假时一律拒绝，什么都不做。
	//
	// 为什么用布尔参数而不是一次性令牌：令牌要么存在内存里（启动器重启即失效，玩家点两次
	// 反而莫名其妙失败），要么存在盘上（多了一个需要清理的状态）。这里的威胁模型是
	// "误调用/脚本调用把唯一一份存档删掉"，那么"必须显式传 confirm=true"已经足够 ——
	// 真正的防手滑在界面那一次二次确认上（要点开确认面板、再点「确认删除」）。
	Confirm bool
	// SessionRunning 由调用方（启动器的会话状态）注入：为真时一律拒绝。
	SessionRunning bool
	// DB 注入用（nil = 默认 SQLite 实现）。
	DB SQLite
	// Now 注入用（nil = time.Now）。
	Now func() time.Time
}

// DeleteResult 是一次删除的结论（界面直接显示）。
type DeleteResult struct {
	// Path 是被删除的存档路径。
	Path string `json:"path"`
	// Deleted 为假表示"本来就没有存档"，这次什么都没删（不是错误，界面照实说）。
	Deleted bool `json:"deleted"`
	// Message 是给人看的一句话结论。
	Message string `json:"message"`
	// Backup 是删除前留下的快照路径（Deleted 为真时一定有值）。
	Backup string `json:"backup"`
	// BackupSize 是备份的字节数。
	BackupSize int64 `json:"backup_size"`
	// Size 是被删除的存档原本的字节数。
	Size int64 `json:"size"`
	// RemovedSidecars 记下列出的附属文件（-wal/-shm/-journal）。
	RemovedSidecars []string `json:"removed_sidecars"`
}

// Delete 删除当前存档（先备份、再移除）。
func Delete(opts DeleteOptions) (DeleteResult, error) {
	// ① 后端侧的二次确认：缺了就是拒绝。放在最前面 —— 连"读一下存档"都不该在没确认时发生。
	if !opts.Confirm {
		return DeleteResult{}, errors.New("删除存档需要显式确认（confirm=true）：这是不可随手调用的操作")
	}
	// ② 游戏在跑绝不删。
	if err := CheckIdle(opts.SessionRunning); err != nil {
		return DeleteResult{}, err
	}
	db := opts.DB
	if db == nil {
		db = DefaultSQLite()
	}
	now := opts.Now
	if now == nil {
		now = time.Now
	}
	savePath := strings.TrimSpace(opts.SavePath)
	if savePath == "" {
		return DeleteResult{}, errors.New("未配置存档路径：请先在「设置」里完成初始化")
	}
	if !filepath.IsAbs(savePath) {
		return DeleteResult{}, fmt.Errorf("存档路径必须是绝对路径，当前是 %q", savePath)
	}

	result := DeleteResult{Path: savePath}

	st, err := Describe(savePath, opts.SessionRunning, db)
	if err != nil {
		return result, err
	}
	if !st.Exists {
		// 本来就没有存档：如实说明"什么都没删"，当成功返回（重复点删除不该报错）。
		result.Message = "当前没有存档文件，无需删除"
		return result, nil
	}
	if st.Size == 0 {
		// 0 字节文件没有可备份的内容，也没有可失去的数据：仍然要求显式确认（上面已过），
		// 直接移除并说明。这不是"删掉了玩家的存档"。
		removed, err := removeSaveAndSidecars(savePath)
		result.RemovedSidecars = removed
		if err != nil {
			return result, fmt.Errorf("删除空存档文件失败：%w", err)
		}
		result.Deleted = true
		result.Message = "存档文件是 0 字节（不是有效存档），已移除"
		return result, nil
	}
	// 当前存档必须可读且完整，否则连备份都做不出来 —— 那正是"删了就没救"的场景，拒绝。
	if !st.Exportable() {
		return result, fmt.Errorf("当前存档不可删除（无法先备份）：%s", st.Reason)
	}

	// ③ 先做快照备份，并**验证它**（能打开 + 完整性自检通过 + 认得出是本项目存档）。
	backupPath := deletedBackupPath(savePath, now())
	if err := os.MkdirAll(filepath.Dir(backupPath), 0o755); err != nil {
		return result, fmt.Errorf("创建备份目录失败（删除已中止，存档未动）：%w", err)
	}
	if err := db.Snapshot(savePath, backupPath); err != nil {
		_ = os.Remove(backupPath)
		return result, fmt.Errorf("删除前备份失败（删除已中止，存档未动）：%w", err)
	}
	if err := CheckCandidate(backupPath, db); err != nil {
		_ = os.Remove(backupPath)
		return result, fmt.Errorf("删除前备份复验未通过（删除已中止，存档未动）：%w", err)
	}
	backupInfo, err := os.Stat(backupPath)
	if err != nil || backupInfo.Size() == 0 {
		_ = os.Remove(backupPath)
		return result, fmt.Errorf("删除前备份没有产出可用文件（删除已中止，存档未动）：%v", err)
	}
	result.Backup = backupPath
	result.BackupSize = backupInfo.Size()
	result.Size = st.Size

	// ④ 备份已经落定并验过，才动活存档：主文件 + 它自己的 -wal/-shm/-journal 一起移除。
	removed, err := removeSaveAndSidecars(savePath)
	result.RemovedSidecars = removed
	if err != nil {
		// 主文件删失败：把情况说清，并明确告诉玩家备份还在（此时存档通常也还在）。
		return result, fmt.Errorf("移除存档失败（删除前备份仍在 %s，可随时找回）：%w", backupPath, err)
	}
	result.Deleted = true
	result.Message = fmt.Sprintf("存档已删除，删除前的存档已备份在 %s（可随时找回）", backupPath)
	return result, nil
}

// removeSaveAndSidecars 移除库文件与它的附属文件，返回实际移除掉的附属文件名。
//
// 为什么必须连 -wal/-shm 一起删：它们是**这份库**的附属文件。只删主文件的话，下次服务端
// 用同一个路径建新库时，SQLite 会看到一份"孤儿 WAL"并尝试按它恢复旧数据 —— 表现正是
// "删了存档，进游戏却还有旧角色"。
//
// 顺序：先删附属（它们没用了），再删主文件。任何一步失败都如实返回错误与已完成的部分。
func removeSaveAndSidecars(savePath string) ([]string, error) {
	var removed []string
	for _, suffix := range []string{"-wal", "-shm", "-journal"} {
		target := savePath + suffix
		if err := os.Remove(target); err != nil {
			if errors.Is(err, os.ErrNotExist) {
				continue
			}
			return removed, fmt.Errorf("移除附属文件 %s 失败：%w", target, err)
		}
		removed = append(removed, filepath.Base(target))
	}
	if err := os.Remove(savePath); err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return removed, nil
		}
		return removed, err
	}
	return removed, nil
}
