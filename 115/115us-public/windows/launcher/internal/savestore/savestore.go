// Package savestore 负责界面上「存档」那一页背后的三件事：**看清存档**、**导出存档**、
// **导入存档**。
//
// 这个包存在的唯一理由，是把"绝不动坏玩家存档"这件事收在一处实现里。三条硬规矩：
//
//  1. **导出/备份一律走只读快照（VACUUM INTO），绝不按路径抄库文件。**
//     活存档是 WAL 模式，最新改动可能整段还躺在 -wal 里（现场实测：主文件 737,280 B、
//     未 checkpoint 的 -wal 3,044,712 B）。只抄主文件得到的是一份残档 —— 实测打开就报
//     `database disk image is malformed`；"主文件 + -wal + -shm 三个一起抄"同样不是快照：
//     抄的中间服务端还在提交，三个文件来自三个时刻，照样能拼出一份不一致的库。
//     VACUUM INTO 是 SQLite 自己的在线备份语义（一个读事务里把整库、含 WAL 里已提交的部分
//     重新写成一份新文件），不需要先 checkpoint，也不会留下半个文件。服务端的备份
//     （server/internal/database/sync.go）与 GM 的读档（gm/internal/dbx）都是这条路 ——
//     三处用同一个做法，读出来的才是同一份档。
//
//  2. **游戏在跑就绝不替换存档。** 服务端握着库、页缓存与 WAL 索引都在它手里，从底下换掉
//     库文件轻则新数据被写回旧库（表现为"导入成功但数据没变"），重则直接把库写坏。
//     所以导入前必须由调用方（启动器的 guardIdle）确认会话空闲，本包再用 CheckIdle 把这条
//     规矩钉死在实现里（而不是只写在界面上）。
//
//  3. **导入是"先验证、再备份、后原子替换、替换后再验证"的四段式，任一步失败都不留半成品。**
//     候选文件先只读打开 + integrity_check + 认表（accounts / characters / storage_migrations）；
//     当前存档先做一份时间戳快照；候选先拷进同目录临时文件并 fsync，再用 os.Rename 顶上，
//     顺手删掉旧库留下的 -wal/-shm（留着会让 SQLite 按旧 WAL 恢复，比不删更糟）；
//     最后只读打开新库复验，失败就用刚才那份快照原样还原。
package savestore

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// BackupDirName 是备份目录名，位于存档库文件所在目录之下（runtime/storage/backup）。
//
// 与服务端的 backups/ 目录刻意分开：那是服务端的整档备份（带 manifest.json、按引擎分目录），
// 这里是启动器在**导入覆盖前**给自己留的一手底牌，两者不要互相踩。
const BackupDirName = "backup"

// backupStampLayout 是备份文件名里的时间戳（可读、可排序：20261006-140312）。
const backupStampLayout = "20060102-150405"

// RequiredTables 是一份文件"看起来像本项目的 DFO 存档"的判据：核心表全都得在。
//
//   - characters / accounts：任何一档存档都必然存在的两张主表（服务端 0001 初始迁移）；
//   - storage_migrations：迁移记录表 —— 少了它说明这不是本项目的库（或者被人手工清过表）。
//
// 判据刻意从严：导入是**覆盖式**的，认错文件的代价是玩家的存档没了（覆盖前虽然会自动备份，
// 但那已经是一次数据损失）。真实存档里这三张表都在（schema 夹具见
// gm/internal/servercompat/storage/testdata/sqlite-schema.sql，共 56 张）。
var RequiredTables = []string{"accounts", "characters", "storage_migrations"}

// Status 是「存档页」要显示的全部事实（路径、存在性、可读性、体积、修改时间、
// 结构完整性、认不认得出是 DFO 存档）。
//
// 每一栏都对应界面上一句人话，见 Message。Exists=false 表示路径本身不存在；
// Readable=false 表示文件在但打不开（被独占、被截断、根本不是 SQLite）；
// IntegrityOK 只在 Readable 为真时有意义。
type Status struct {
	Path string `json:"path"`
	// Dir 是库文件所在目录（界面的「打开目录」与「导出存档」的默认目录都用它）。
	Dir string `json:"dir"`
	// BackupDir 是导入前自动备份的落点（runtime/storage/backup）。
	BackupDir string `json:"backup_dir"`

	Exists       bool   `json:"exists"`
	Size         int64  `json:"size"`
	ModifiedAt   string `json:"modified_at"`  // RFC3339；文件不存在时为空串
	Readable     bool   `json:"readable"`     // 能以只读方式打开
	IntegrityOK  bool   `json:"integrity_ok"` // PRAGMA integrity_check == "ok"
	LooksLikeDFO bool   `json:"looks_like_dfo"`

	// Tables 是库里认出来的必需表数量（LooksLikeDFO 为真时等于 len(RequiredTables)）。
	Tables int `json:"tables"`

	// SessionRunning 由调用方（启动器的会话状态）注入：游戏环境在跑时，导入必须被拒绝。
	SessionRunning bool `json:"session_running"`

	// Configured 报告活动档（runtime/storage/local.json）里是不是**写实**了 sqlite_path。
	// 为假时服务端根本起不来（它拒绝相对路径），所以这时该说的是"先去「设置」页初始化"，
	// 而不是"服务端首次连接会建库"。
	Configured bool `json:"configured"`

	// Reason 是"当前状态为什么不能导出/导入"的一句话（能导出导入时为空串）；
	// Message 是给界面直接显示的一行状态文案。
	Reason  string `json:"reason"`
	Message string `json:"message"`
}

// Exportable 报告当前存档能不能导出（备份是同一条路，所以共用这个判据）。
//
// 要求 LooksLikeDFO：导出一份"能打开、完整、但不是本项目存档"的库没有意义（玩家拿到的
// 是一个打不开游戏的文件），而且那说明 local.json 指错了地方 —— 这时该说清事实，
// 而不是继续往错的方向搬文件。
func (s Status) Exportable() bool { return s.Exists && s.Readable && s.IntegrityOK && s.LooksLikeDFO }

// Importable 报告当前存档能不能被导入覆盖。
//
// 与 Exportable 的区别只有一条：文件**不存在**时导入仍然成立 —— 那正是"服务端还没建库，
// 玩家想先把一份存档放进去"的场景（覆盖前的备份会如实说明"还没有存档，无需备份"）。
// 会话在跑、或者原地那份库打不开/已损坏/不是本项目存档，则一律拒绝。
func (s Status) Importable() bool {
	if s.SessionRunning {
		return false
	}
	if !s.Exists {
		return true
	}
	return s.Readable && s.IntegrityOK && s.LooksLikeDFO
}

// Describe 读出当前存档的真实状态。
//
// db 为 nil 时用默认的 SQLite 实现（测试注入假实现用）。
// sessionRunning 由调用方传入（启动器的会话阶段）；configured 表示活动档里已经写实了
// sqlite_path（services 里的调用点用 config.SQLitePathConfigured 拿真值，包内调用默认 true）。
func Describe(path string, sessionRunning bool, db SQLite) (Status, error) {
	return DescribeWith(path, sessionRunning, true, db)
}

// DescribeWith 是 Describe 的完整形态（多一个"档位是否写实"的入参）。
func DescribeWith(path string, sessionRunning, configured bool, db SQLite) (Status, error) {
	if strings.TrimSpace(path) == "" {
		return Status{}, errors.New("未配置存档路径：请先在「设置」里完成初始化（启动器会写一份 runtime/storage/local.json）")
	}
	if db == nil {
		db = DefaultSQLite()
	}
	if !filepath.IsAbs(path) {
		return Status{}, fmt.Errorf("存档路径必须是绝对路径，当前是 %q（相对路径会按进程当前目录解析，启动器与服务端会落到两个地方）", path)
	}
	st := Status{
		Path:           path,
		Dir:            filepath.Dir(path),
		BackupDir:      filepath.Join(filepath.Dir(path), BackupDirName),
		SessionRunning: sessionRunning,
		Configured:     configured,
	}
	info, err := os.Stat(path)
	switch {
	case err == nil && info.IsDir():
		st.Exists = true
		st.Reason = "存档路径指向的是一个目录，不是库文件"
		st.Message = "存档位置异常：" + st.Reason
		return st, nil
	case err == nil:
		st.Exists = true
		st.Size = info.Size()
		st.ModifiedAt = info.ModTime().Format(time.RFC3339)
	case os.IsNotExist(err):
		if configured {
			st.Reason = "存档文件还不存在（服务端首次连接时会自己建库，先启动一次游戏即可；也可以直接导入一份存档）"
		} else {
			st.Reason = "存档文件还不存在，而且活动档还没写实 sqlite_path：服务端起不来，也没法确定库该放在哪"
		}
		st.Message = "存档尚未生成：" + st.Reason
		return st, nil
	default:
		st.Reason = "读取存档文件信息失败：" + err.Error()
		st.Message = "存档不可读：" + st.Reason
		return st, nil
	}

	if st.Size == 0 {
		st.Reason = "存档文件是 0 字节（多半是上次写入被中断留下的空文件）"
		st.Message = "存档不可读：" + st.Reason
		return st, nil
	}

	probe, err := db.Probe(path)
	if err != nil {
		st.Reason = "无法以只读方式打开存档：" + err.Error()
		st.Message = "存档不可读：" + st.Reason
		return st, nil
	}
	st.Readable = true
	st.IntegrityOK = probe.IntegrityOK()
	st.Tables = probe.RequiredTableCount(RequiredTables)
	st.LooksLikeDFO = st.Tables == len(RequiredTables)

	if !st.IntegrityOK {
		st.Reason = "完整性自检未通过：" + probe.IntegrityDetail()
		st.Message = "存档已损坏，请勿覆盖：" + st.Reason
		return st, nil
	}
	if !st.LooksLikeDFO {
		st.Reason = "这不是本项目的 DFO 存档（缺少 " + strings.Join(missingTables(probe, RequiredTables), "、") + " 表）"
		st.Message = "存档结构不认识：" + st.Reason
		return st, nil
	}

	st.Message = describeOK(st)
	if st.SessionRunning {
		st.Reason = sessionRunningReason
	}
	return st, nil
}

// sessionRunningReason 是"游戏在跑，导入被拒绝"的唯一文案（界面与日志共用）。
const sessionRunningReason = "游戏环境正在运行，请先点「停止游戏」再导入存档"

// CheckIdle 把「游戏在跑不许替换存档」这条规矩钉在实现里。
//
// 为什么不能只靠界面把按钮置灰：界面是提示，不是约束。调用方（RPC handler）必须同样过一遍，
// 这样即便有人用脚本直接调 RPC，也不可能在服务端握着库的时候把库从底下换掉。
func CheckIdle(sessionRunning bool) error {
	if sessionRunning {
		return errors.New(sessionRunningReason)
	}
	return nil
}

// EnsureParentDir 建出库文件所在目录（已存在时什么都不做）。
func EnsureParentDir(path string) error {
	dir := filepath.Dir(strings.TrimSpace(path))
	if dir == "" || dir == "." {
		return errors.New("存档路径没有上一级目录，无法创建")
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return fmt.Errorf("创建存档目录失败（%s）：%w", dir, err)
	}
	return nil
}

// FileState 描述"路径上有没有文件、能不能读"——比 Status 更粗，但**不碰数据库**。
//
// 用途：导入一份尚不存在的存档之前，程序需要先知道"目标是不是已经有一份打不开的库"，
// 而这时候连"它是不是 SQLite"都不该去尝试（那会写 -shm）。所以这里只做文件系统层的判断。
type FileState int

const (
	// FileStateMissing：路径上什么都没有。
	FileStateMissing FileState = iota
	// FileStateFile：路径上是一份普通文件（能不能读另说）。
	FileStateFile
	// FileStateDir：路径是一个目录。
	FileStateDir
	// FileStateOther：读不动（权限、被独占……）。
	FileStateOther
)

// FileStateOf 只看文件系统，不打开数据库。
func FileStateOf(path string) FileState {
	info, err := os.Stat(strings.TrimSpace(path))
	switch {
	case err == nil && info.IsDir():
		return FileStateDir
	case err == nil:
		return FileStateFile
	case os.IsNotExist(err):
		return FileStateMissing
	default:
		return FileStateOther
	}
}

// describeOK 拼"一切正常"那一行（存在 / 可读 / 大小 / 修改时间）。
func describeOK(st Status) string {
	return fmt.Sprintf("存在 · 可读 · %s · 最后写入 %s", HumanSize(st.Size), humanTime(st.ModifiedAt))
}

// HumanSize 把字节数写成界面上的短文本（与 app.js 的 fmtSize 同一档位口径）。
func HumanSize(n int64) string {
	if n < 1024 {
		return fmt.Sprintf("%d B", n)
	}
	units := []string{"KB", "MB", "GB", "TB"}
	value := float64(n)
	for _, u := range units {
		value /= 1024
		if value < 1024 {
			return fmt.Sprintf("%.1f %s", value, u)
		}
	}
	return fmt.Sprintf("%.1f PB", value)
}

// humanTime 把 RFC3339 写成"2026-10-06 14:03:12"（解析不了就原样返回）。
func humanTime(rfc3339 string) string {
	if rfc3339 == "" {
		return "—"
	}
	moment, err := time.Parse(time.RFC3339, rfc3339)
	if err != nil {
		return rfc3339
	}
	return moment.Format("2006-01-02 15:04:05")
}

// missingTables 列出库里缺的必需表（用来把拒绝理由说具体）。
func missingTables(probe Probe, required []string) []string {
	var missing []string
	for _, name := range required {
		if !probe.HasTable(name) {
			missing = append(missing, name)
		}
	}
	return missing
}

// CheckCandidate 验证一份**候选**存档文件，通过时返回它的体积。
//
// 三道关，缺一不可（任何一道不过，导入都被拒绝、当前存档一个字节都不动）：
//   - 文件头必须是 "SQLite format 3\0"：比对哈希只能证明"文件没被改过"，
//     证明不了"它是一份 SQLite 库"；指错文件的代价是把玩家存档覆盖掉；
//   - 只读打开 + PRAGMA integrity_check：残档/半截文件在这里被拦住；
//   - 必需的几张表都在：挡住"别的程序的 SQLite 库"与"本项目的空库"。
//
// 打开方式与 Describe 一致（mode=ro，**不加** immutable）：候选若是别人从活存档手里
// 抄出来的带 -wal 的残档，这里也要按 SQLite 的真实语义去读它。
func CheckCandidate(path string, db SQLite) error {
	if db == nil {
		db = DefaultSQLite()
	}
	info, err := os.Stat(path)
	if err != nil {
		return fmt.Errorf("读取所选文件失败：%w", err)
	}
	if info.IsDir() {
		return fmt.Errorf("所选的是一个目录，不是存档文件：%s", path)
	}
	if info.Size() == 0 {
		return fmt.Errorf("所选文件是 0 字节（不是存档）：%s", path)
	}
	if err := checkSQLiteHeader(path); err != nil {
		return err
	}
	probe, err := db.Probe(path)
	if err != nil {
		return fmt.Errorf("所选文件打不开（不是可用的 SQLite 存档）：%w", err)
	}
	if !probe.IntegrityOK() {
		return errors.New("所选文件完整性自检未通过：" + probe.IntegrityDetail())
	}
	if missing := missingTables(probe, RequiredTables); len(missing) > 0 {
		return fmt.Errorf("所选文件不是本项目的 DFO 存档（缺少 %s 表）", strings.Join(missing, "、"))
	}
	return nil
}

// checkSQLiteHeader 读文件头 16 字节，确认是 SQLite 库。
func checkSQLiteHeader(path string) error {
	file, err := os.Open(path)
	if err != nil {
		return fmt.Errorf("读取所选文件失败：%w", err)
	}
	defer file.Close()
	header := make([]byte, len(sqliteMagic))
	if _, err := readFull(file, header); err != nil {
		return fmt.Errorf("%s 读不出 SQLite 文件头（文件被截断或不是数据库）：%w", path, err)
	}
	if string(header) != sqliteMagic {
		return fmt.Errorf("%s 不是 SQLite 存档（文件头不符），拒绝用它覆盖当前存档", path)
	}
	return nil
}

// sqliteMagic 是 SQLite 库文件固定的 16 字节文件头。
const sqliteMagic = "SQLite format 3\x00"

// readFull 读满 buf（io.ReadFull 的一行封装：本包只在读文件头处用一次）。
func readFull(file *os.File, buf []byte) (int, error) {
	total := 0
	for total < len(buf) {
		n, err := file.Read(buf[total:])
		total += n
		if err != nil {
			return total, err
		}
	}
	return total, nil
}

// BackupPath 给出"当前这一次导入"要用的备份文件路径。
//
// 命名沿用业主口径（runtime/storage/backup/dfolan-<stamp>.sqlite3）：时间戳可读可排序，
// 同一秒内导两次也不会互相覆盖（-2、-3……）。
func BackupPath(path string, now time.Time) string {
	return backupPath(path, "", now)
}

// deletedBackupPath 是"删除存档"留下的那份备份的路径（dfolan-deleted-<stamp>.sqlite3）。
//
// 与导入备份只差文件名里的一个 -deleted：一眼就能看出这份备份是"某次删除留下的"，
// 而不是"某次导入前的存档"。两种备份放同一个目录，玩家想找回时不用猜。
func deletedBackupPath(path string, now time.Time) string {
	return backupPath(path, "-deleted", now)
}

// backupPath 拼备份路径：<storage>/backup/<库名><mark>-<时间戳>.sqlite3。
func backupPath(path, mark string, now time.Time) string {
	dir := filepath.Join(filepath.Dir(path), BackupDirName)
	base := fmt.Sprintf("%s%s-%s.sqlite3", trimExt(filepath.Base(path)), mark, now.Format(backupStampLayout))
	return uniquePath(filepath.Join(dir, base))
}

// trimExt 去掉扩展名（dfolan.sqlite3 → dfolan）。
func trimExt(name string) string {
	if ext := filepath.Ext(name); ext != "" {
		return strings.TrimSuffix(name, ext)
	}
	return name
}

// uniquePath 在路径已存在时追加 -2、-3……（同一秒内重复导入不会互相覆盖）。
func uniquePath(path string) string {
	if _, err := os.Stat(path); os.IsNotExist(err) {
		return path
	}
	for i := 2; i < 1000; i++ {
		candidate := fmt.Sprintf("%s-%d%s", strings.TrimSuffix(path, filepath.Ext(path)), i, filepath.Ext(path))
		if _, err := os.Stat(candidate); os.IsNotExist(err) {
			return candidate
		}
	}
	return fmt.Sprintf("%s-%d%s", strings.TrimSuffix(path, filepath.Ext(path)), time.Now().UnixNano(), filepath.Ext(path))
}

// sqlite 是默认的 SQLite 实现（进程内单例：database/sql 自己管连接池）。
//
// 是变量而不是常量：包内测试会把它换成"默认行为 + 某一次 Probe 故意失败"的替身，
// 用来覆盖"替换后复验失败 ⇒ 还原备份"这条最难自然构造的分支。
var sqlite SQLite = newSQLiteAdapter()

// DefaultSQLite 返回默认的 SQLite 实现。
func DefaultSQLite() SQLite { return sqlite }
