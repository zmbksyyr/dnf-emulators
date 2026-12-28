package savestore

// import.go 实现「导入存档」：用玩家选的一份库文件**替换**当前存档。
//
// 这是整个存档页里唯一会改数据的操作，所以流程写成四段式，任何一段失败都不留半成品：
//
//	① 会话必须空闲   —— 服务端握着库的时候从底下换文件，新数据会被写回旧库（表现为
//	                    "导入成功但数据没变"），甚至把库写坏。这条规矩用 CheckIdle 钉在实现里。
//	② 两边都先验证   —— 当前存档必须可读且完整（否则连备份都做不出来，直接拒绝、不动任何文件）；
//	                    候选文件必须过三道关（文件头 / integrity_check / 必需表），
//	                    任何一道不过就"明确报错 + 当前存档一个字节不变"。
//	③ 先备份再替换   —— 当前存档先做一份时间戳快照进 runtime/storage/backup/；
//	                    候选先拷进**同目录**临时文件并 fsync，再用 os.Rename 顶上（原子），
//	                    随后删掉旧库留下的 -wal/-shm（留着会让 SQLite 按旧 WAL 恢复，
//	                    比不删更糟：表现为"覆盖成功但数据没变"）。
//	④ 替换后再验证   —— 只读打开新库复查；失败就把 ③ 里那份备份原样还原并如实报告。
//
// 覆盖前的自动备份不是"可选的好习惯"，而是这条链路上唯一能救回玩家的东西：所以备份失败
// 一律中止（不存在"没备份成功也照覆盖"）。

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

// ImportOptions 是一次导入的入参。
type ImportOptions struct {
	// SavePath 是当前活动存档的库文件路径（绝对路径）。
	SavePath string
	// Candidate 是玩家在「打开」对话框里选的那份库文件（绝对路径）。
	Candidate string
	// SessionRunning 由调用方（启动器的会话状态）注入：为真时一律拒绝。
	SessionRunning bool
	// DB 注入用（nil = 默认 SQLite 实现）。
	DB SQLite
	// Now 注入用（nil = time.Now）。
	Now func() time.Time
}

// ImportResult 是一次导入的结论（界面直接显示）。
type ImportResult struct {
	// Path 是最终落地的存档路径（= SavePath）。
	Path string `json:"path"`
	// Size 是新存档的字节数。
	Size int64 `json:"size"`
	// Candidate 是导入来源。
	Candidate string `json:"candidate"`
	// Backup 是覆盖前自动留下的快照路径（当前存档原本不存在时为空串）。
	Backup string `json:"backup"`
	// BackupNote 解释 Backup 为空的原因（"原本就没有存档，无需备份"）。
	BackupNote string `json:"backup_note"`
	// Rows 是新存档里的关键行数（角色 / 账号），让玩家一眼看出"导进来的这档有几级货"。
	Characters int64 `json:"characters"`
	Accounts   int64 `json:"accounts"`
	// Verified 为真表示替换后复验通过。
	Verified bool `json:"verified"`
}

// Import 用 candidate 替换当前存档。
func Import(opts ImportOptions) (ImportResult, error) {
	// ① 会话必须空闲。放在最前面：游戏在跑时连"读一下当前存档"都可能读到写了一半的状态，
	// 更没有资格谈替换。
	if err := CheckIdle(opts.SessionRunning); err != nil {
		return ImportResult{}, err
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
	candidate := strings.TrimSpace(opts.Candidate)
	if candidate == "" {
		return ImportResult{}, errors.New("未选择要导入的存档文件")
	}
	if !filepath.IsAbs(candidate) {
		return ImportResult{}, fmt.Errorf("导入来源必须是绝对路径：%q", candidate)
	}
	// 把存档自己当候选：没有意义（覆盖成自己），而且第三步会先把当前存档快照走、再原地搬
	// 一遍，纯属冒险。直接拒绝。
	if sameFile(savePath, candidate) {
		return ImportResult{}, fmt.Errorf("所选文件就是当前存档本身：%s", candidate)
	}

	// ②-a 候选先验证：这是"玩家选错文件"最常见的一道闸，必须在动任何东西之前过。
	if err := CheckCandidate(candidate, db); err != nil {
		return ImportResult{}, err
	}
	candidateInfo, err := os.Stat(candidate)
	if err != nil {
		return ImportResult{}, fmt.Errorf("读取所选文件失败：%w", err)
	}

	// ②-b 当前存档的真实状态：可读且完整才允许被覆盖（否则连备份都做不出来）。
	st, err := Describe(savePath, opts.SessionRunning, db)
	if err != nil {
		return ImportResult{}, err
	}
	if !st.Importable() {
		return ImportResult{}, fmt.Errorf("当前存档不满足导入条件：%s", st.Reason)
	}
	if err := os.MkdirAll(filepath.Dir(savePath), 0o755); err != nil {
		return ImportResult{}, fmt.Errorf("创建存档目录失败：%w", err)
	}

	result := ImportResult{Path: savePath, Candidate: candidate}

	// ③ 先备份当前存档（快照，不是抄文件；理由见包注释）。
	if st.Exists {
		backupPath := BackupPath(savePath, now())
		if err := os.MkdirAll(filepath.Dir(backupPath), 0o755); err != nil {
			return ImportResult{}, fmt.Errorf("创建备份目录失败（导入已中止，当前存档未动）：%w", err)
		}
		if err := db.Snapshot(savePath, backupPath); err != nil {
			_ = os.Remove(backupPath)
			return ImportResult{}, fmt.Errorf("覆盖前自动备份失败（导入已中止，当前存档未动）：%w", err)
		}
		if err := CheckCandidate(backupPath, db); err != nil {
			_ = os.Remove(backupPath)
			return ImportResult{}, fmt.Errorf("覆盖前自动备份复验未通过（导入已中止，当前存档未动）：%w", err)
		}
		result.Backup = backupPath
	} else {
		result.BackupNote = "当前还没有存档（服务端尚未建库），无需备份"
	}

	// ③-b 候选 → 同目录临时文件 → 原子顶上。
	tmp := fmt.Sprintf("%s.import-%s.tmp", savePath, now().Format("20060102150405.000000000"))
	removeWithSidecars(tmp)
	if err := copyFileSynced(candidate, tmp); err != nil {
		removeWithSidecars(tmp)
		return result, fmt.Errorf("准备导入副本失败（当前存档未动）：%w", err)
	}
	// 先验**即将落地的这份临时副本**：它必须与玩家选的文件逐字节一致、能只读打开、完整性通过。
	// 这样"顶上去的东西"在落地之前就已经被证明是好的（④ 那一步是落地之后的复查）。
	if err := verifyPrepared(tmp, candidate, candidateInfo.Size(), db); err != nil {
		removeWithSidecars(tmp)
		return result, fmt.Errorf("导入副本校验未通过（当前存档未动）：%w", err)
	}
	if err := replaceFile(tmp, savePath); err != nil {
		removeWithSidecars(tmp)
		return result, fmt.Errorf("替换存档失败（当前存档未动）：%w", err)
	}

	// ④ 替换后复验。失败就还原备份 —— 这是"绝不把玩家留在一份坏档上"的最后一道保险。
	if err := verifyReplaced(savePath, candidateInfo.Size(), db); err != nil {
		if result.Backup != "" {
			if restoreErr := restoreFromBackup(result.Backup, savePath); restoreErr != nil {
				return result, fmt.Errorf("导入后复验失败（%v），且还原备份也失败了（%v）：请手动把 %s 复制回 %s",
					err, restoreErr, result.Backup, savePath)
			}
			return result, fmt.Errorf("导入后复验失败（%v），已还原导入前的存档：%s", err, result.Backup)
		}
		return result, fmt.Errorf("导入后复验失败（%v）：当前存档目录里原本没有存档，请先启动一次游戏让服务端建库", err)
	}

	// ⑤ 收尾：把目录收拾回"干净的单文件"形态。
	//
	// 为什么不是删一次就完：几处只读打开（临时副本的校验、替换后的复验）都会让 SQLite 在库
	// 文件旁边建出 -wal/-shm，而 Go 的 database/sql 连接池与驱动的 finalizer 可能在我们删完之后
	// 才真正把连接收干净，收尾时又补建一次 —— 结果就是"导入成功了，存档旁边却躺着临时副本的
	// 附属文件"。它们本身无害（空 -wal + 读索引），但"存档目录里有来历不明的附属文件"正是最
	// 容易让人误判的状态（以为旧库的 WAL 还在），所以删两轮、中间让出一次调度。
	removeWithSidecars(tmp)
	sweepLeftoverSidecars(savePath)

	info, err := os.Stat(savePath)
	if err != nil {
		return result, fmt.Errorf("导入已完成，但读取新存档信息失败：%w", err)
	}
	result.Size = info.Size()
	result.Verified = true
	// 行数只用于展示：读不出来不影响导入结论（上面复验已经过了）。
	if _, rows, err := stateOf(savePath, "characters"); err == nil {
		result.Characters = rows
	}
	if _, rows, err := stateOf(savePath, "accounts"); err == nil {
		result.Accounts = rows
	}
	return result, nil
}

// verifyPrepared 校验"即将顶上去的那份临时副本"：与玩家选的文件逐字节一致、只读打开通过、
// 完整性自检通过、必需表都在。任何一条不过都返回错误 —— 此时当前存档一个字节都没动。
func verifyPrepared(prepared, candidate string, wantSize int64, db SQLite) error {
	if err := checkSQLiteHeader(prepared); err != nil {
		return err
	}
	gotSum, err := fileSHA256(prepared)
	if err != nil {
		return err
	}
	wantSum, err := fileSHA256(candidate)
	if err != nil {
		return err
	}
	if gotSum != wantSum {
		return fmt.Errorf("导入副本与所选文件的 sha256 不一致（%s / %s）", gotSum, wantSum)
	}
	if info, err := os.Stat(prepared); err != nil || info.Size() != wantSize {
		return fmt.Errorf("导入副本大小与所选文件不一致（%v / %d）", err, wantSize)
	}
	return CheckCandidate(prepared, db)
}

// verifyReplaced 复查刚替换上去的存档：大小与候选一致、只读打开通过、完整性自检通过、
// 必需表都在。任何一条不过都视为"这次替换不成立"。
func verifyReplaced(savePath string, wantSize int64, db SQLite) error {
	info, err := os.Stat(savePath)
	if err != nil {
		return fmt.Errorf("读不到替换后的存档：%w", err)
	}
	if info.Size() != wantSize {
		return fmt.Errorf("替换后的存档大小 %d 与所选文件 %d 不一致", info.Size(), wantSize)
	}
	return CheckCandidate(savePath, db)
}

// restoreFromBackup 把备份文件原样拷回存档路径（同样走临时文件 + 原子替换）。
func restoreFromBackup(backupPath, savePath string) error {
	tmp := savePath + ".restore.tmp"
	_ = os.Remove(tmp)
	if err := copyFileSynced(backupPath, tmp); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	return replaceFile(tmp, savePath)
}

// fileSHA256 算一个文件的十六进制 sha256（用于"落地的副本与所选文件逐字节一致"这条断言）。
func fileSHA256(path string) (string, error) {
	file, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer file.Close()
	digest := sha256.New()
	if _, err := io.Copy(digest, file); err != nil {
		return "", err
	}
	return hex.EncodeToString(digest.Sum(nil)), nil
}

// stateOf 只读读出某张表的行数与 user_version（展示用）。
func stateOf(path, table string) (int, int64, error) {
	db, err := openReadonly(path)
	if err != nil {
		return 0, 0, err
	}
	defer db.Close()
	var version int
	if err := db.QueryRow("PRAGMA user_version").Scan(&version); err != nil {
		return 0, 0, err
	}
	var rows int64
	if err := db.QueryRow("SELECT count(*) FROM " + quoteIdent(table)).Scan(&rows); err != nil {
		return 0, 0, err
	}
	return version, rows, nil
}

// copyFileSynced 把 src 复制成 dst（先写临时名再改名由调用方负责）。
//
// 为什么要 fsync：替换存档的那一刻，这份副本必须**已经落到盘上**。只 Close 不 Sync 的话，
// 掉电/蓝屏时可能出现"目录项已经指向新名字、内容还在系统缓存里"的场面 —— 那正是玩家
// 最不能承受的一种坏法。
func copyFileSynced(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		out.Close()
		_ = os.Remove(dst)
		return err
	}
	if err := out.Sync(); err != nil {
		out.Close()
		_ = os.Remove(dst)
		return err
	}
	if err := out.Close(); err != nil {
		_ = os.Remove(dst)
		return err
	}
	return nil
}

// replaceFile 用 src 替换 dest，并清掉 dest 可能残留的 WAL/journal 附属文件。
//
// 顺序很关键：**先 os.Rename（原子替换），再删 sidecar**。
//   - 先 Rename：Windows 的 MoveFileEx(MOVEFILE_REPLACE_EXISTING) 语义是"一次原子替换"，
//     任何时刻 dest 要么是旧文件、要么是新文件，不存在"存档不见了"的窗口；
//   - 后删 sidecar：-wal/-shm/-journal 是**旧库**的附属文件，留着会让 SQLite 下次打开时
//     按旧 WAL 恢复，表现为"覆盖成功但数据没变"，甚至损坏新库；
//   - Rename 失败（目标被别的进程占着）时兜底"删掉再改名"，并如实报错，绝不静默放过。
func replaceFile(src, dest string) error {
	if err := os.Rename(src, dest); err != nil {
		if removeErr := os.Remove(dest); removeErr != nil && !errors.Is(removeErr, os.ErrNotExist) {
			return fmt.Errorf("替换 %s 失败：%w", dest, err)
		}
		if err2 := os.Rename(src, dest); err2 != nil {
			return fmt.Errorf("替换 %s 失败：%w", dest, err2)
		}
	}
	return removeSidecars(dest)
}

// removeSidecars 删掉库文件旁边的 -wal/-shm/-journal。
//
// 只删这三个**属于这份库**的文件，绝不碰目录里别的东西（备份、导出文件都在别的目录/别的名字）。
func removeSidecars(dest string) error {
	var firstErr error
	for _, suffix := range []string{"-wal", "-shm", "-journal"} {
		if err := os.Remove(dest + suffix); err != nil && !errors.Is(err, os.ErrNotExist) && firstErr == nil {
			firstErr = fmt.Errorf("清理旧库附属文件 %s 失败：%w", dest+suffix, err)
		}
	}
	return firstErr
}

// removeWithSidecars 移除一个库文件与它的附属文件（收尾用，失败只记在返回值里）。
//
// 为什么必须连附属一起删：只读打开过一份库之后，SQLite 会在它旁边留下 -wal/-shm。
// 临时文件（.import-*.tmp）如果只删主文件，目录里就会永远躺着两个同名附属文件。
func removeWithSidecars(dest string) {
	_ = removeSidecars(dest)
	_ = os.Remove(dest)
}

// sweepLeftoverSidecars 再扫一遍库文件旁边的附属文件，把"删完之后又被补建出来"的那一份收掉。
//
// 背景：database/sql 的连接池与 modernc 驱动的 finalizer 可能在我们删完之后才把连接真正
// 关掉，关闭时 SQLite 会重新建出 -shm（读索引）。只删一轮时实测能稳定复现"导入成功了，
// 存档旁边却留下 .import-*.tmp-wal / -shm"。这里让出一次调度再删一轮，把这种时序补掉。
//
// 注意：判定"是不是旧库残留"的硬标准始终是 -wal/-journal 里**有没有内容**（见调用方的注释），
// 这里只是把目录收拾干净，不是正确性的依靠。
func sweepLeftoverSidecars(dest string) {
	runtime.Gosched()
	time.Sleep(2 * time.Millisecond)
	_ = removeSidecars(dest)
}
