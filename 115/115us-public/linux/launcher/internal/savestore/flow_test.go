package savestore

// flow_test.go 是导出/导入的**集成**测试：全部用真实的 SQLite 库文件（WAL 模式），
// 不用替身，因为这里要证明的正是"文件层面到底发生了什么"。
//
// 两个必须钉死的结论：
//   - 导出：WAL 里还没 checkpoint 的最新提交必须进快照；原档的主文件与 sidecar 一个字节都不能变。
//   - 导入：替换成功时留下时间戳备份、清掉旧库的 -wal/-shm；候选不合法时当前存档逐字节不变；
//     游戏在跑时一律拒绝；替换后复验失败时要还原备份。

import (
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"testing"
	"time"
)

// ---------- 导出 ----------

// TestExportSnapshotIncludesUncheckpointedWAL 钉住导出机制本身。
//
// 夹具刻意是"小库 + 未 checkpoint 的 -wal"（真存档的现场：主文件 737,280 B、-wal 3,044,712 B）：
// 建表与插入都不通过 writer 之外的连接，所以提交先落 -wal；defer writer.Close() 到用例结束
// 才执行（关连接时 SQLite 会顺手 checkpoint 并删掉 -wal），因此"导出"这一步里 -wal 一定还在。
//
// 回归判据（三种都实测会红）：
//   - 把 Snapshot 退回"按字节复制主文件" ⇒ 快照里读不出 characters 表；
//   - 给只读连接加 immutable=1（它会无视 -wal）⇒ 同样读不出；
//   - 在导出前对该库跑一次写型 PRAGMA（例如 _journal_mode=WAL）⇒ 原档的 sidecar 指纹就变了。
func TestExportSnapshotIncludesUncheckpointedWAL(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")

	writer := openWriter(t, save)
	defer writer.Close()
	exec := func(stmt string) {
		t.Helper()
		if _, err := writer.Exec(stmt); err != nil {
			t.Fatalf("%s 失败：%v", stmt, err)
		}
	}
	exec(`CREATE TABLE storage_migrations(id INTEGER PRIMARY KEY, name TEXT NOT NULL)`)
	exec(`CREATE TABLE accounts(id INTEGER PRIMARY KEY, name TEXT NOT NULL)`)
	exec(`CREATE TABLE characters(id INTEGER PRIMARY KEY, account_id INTEGER NOT NULL, name TEXT NOT NULL)`)
	exec(`INSERT INTO accounts(id,name) VALUES(1,'probe')`)
	exec(`INSERT INTO characters(id,account_id,name) VALUES(1,1,'角色一号')`)
	exec(`PRAGMA user_version = 1`)
	// 第二笔提交：只写在 -wal 里的那一笔（快照必须看得到它，只抄主文件的做法看不到）。
	exec(`INSERT INTO characters(id,account_id,name) VALUES(2,1,'角色二号')`)
	exec(`PRAGMA user_version = 2`)

	// 夹具前提：-wal 存在且非空，主文件还没被 checkpoint 长大。
	if info, err := os.Stat(save + "-wal"); err != nil || info.Size() == 0 {
		t.Fatalf("夹具前提不成立（%s 不存在或为空）：err=%v", save+"-wal", err)
	}
	beforeMain := sha256Of(t, save)
	beforeSide := sidecarSizes(t, save)

	dest := filepath.Join(t.TempDir(), "我的存档.sqlite3")
	clock := time.Date(2026, 10, 6, 14, 3, 12, 0, time.Local)
	result, err := Export(ExportOptions{
		SavePath: save,
		Dest:     dest,
		DB:       nil,
		Now:      func() time.Time { return clock },
	})
	if err != nil {
		t.Fatalf("导出失败：%v", err)
	}
	if result.Path != dest {
		t.Fatalf("导出落点应为 %s，实际 %s", dest, result.Path)
	}
	if result.Size == 0 {
		t.Fatal("导出结果没有大小")
	}
	if !strings.Contains(result.Backend, "VACUUM INTO") {
		t.Errorf("结论里要说明快照是怎么做出来的，实际：%s", result.Backend)
	}

	// ① 快照必须包含**最新的**已提交内容（含只躺在 -wal 里的第二笔）。
	if version, rows := stateOfForTest(t, dest, "characters"); version != 2 || rows != 2 {
		t.Fatalf("快照读出来 uv=%d rows=%d，want uv=2 rows=2 —— WAL 里未 checkpoint 的改动被漏掉了"+
			"（导出必须走只读连接 + VACUUM INTO，不能按路径抄主文件）", version, rows)
	}
	if names := characterNames(t, dest); strings.Join(names, ",") != "角色一号,角色二号" {
		t.Fatalf("快照里的角色名不对：%v", names)
	}
	// ② 快照自身必须是一份合法存档（能被 CheckCandidate 放行）。
	if err := CheckCandidate(dest, nil); err != nil {
		t.Fatalf("导出的文件没通过候选校验：%v", err)
	}
	// ③ 原档一个字节都没动：主文件 sha256 与 sidecar 指纹都跟导出前一致。
	if after := sha256Of(t, save); after != beforeMain {
		t.Fatalf("导出动了原档主文件（sha256 变了）\n before %s\n after  %s", beforeMain, after)
	}
	assertSameSidecars(t, save, beforeSide)
	// ④ 快照旁边不许留下 -wal/-shm：它是自洽的独立副本，"读一遍"不该弄出附属文件。
	if extra := entriesIn(t, filepath.Dir(dest)); len(extra) != 1 || extra[0] != filepath.Base(dest) {
		t.Fatalf("导出目录里出现了多余文件（快照应当是自洽的单文件）：%v", extra)
	}
	// ⑤ 原档仍然读得到最新的两行（证明我们没把它读坏）。
	if version, rows := stateOfForTest(t, save, "characters"); version != 2 || rows != 2 {
		t.Fatalf("导出后原档读出 uv=%d rows=%d，want uv=2 rows=2", version, rows)
	}
}

// TestExportRefusesUnreadableSave 钉住"导不了就别给按钮"：存档不存在 / 是垃圾文件 /
// 是别的程序的库时，Export 必须明确报错，且不在目标位置留下任何文件。
func TestExportRefusesUnreadableSave(t *testing.T) {
	dir := t.TempDir()
	dest := filepath.Join(dir, "out.sqlite3")

	cases := []struct {
		name string
		path string
		want string
	}{
		{"不存在的存档", filepath.Join(dir, "missing.sqlite3"), "不可导出"},
		{"垃圾文件", filepath.Join(dir, "junk.sqlite3"), "不可导出"},
	}
	writeBytes(t, cases[1].path, []byte(strings.Repeat("junk", 100)))
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			_, err := Export(ExportOptions{SavePath: tc.path, Dest: dest})
			if err == nil {
				t.Fatal("不可读的存档必须被拒绝")
			}
			if !strings.Contains(err.Error(), tc.want) {
				t.Errorf("拒绝理由应包含 %q，实际：%v", tc.want, err)
			}
			if _, statErr := os.Stat(dest); statErr == nil {
				t.Error("被拒绝的导出不该在目标位置留下文件")
			}
		})
	}
}

// TestExportRefusesDestinationIsSave 钉住"导出到存档自己头上"必须被拒绝：
// 那等于用快照覆盖活存档，而且会把服务端正在写的库换掉。
func TestExportRefusesDestinationIsSave(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	seedSave(t, save, saveFixture{Characters: 1, Accounts: 1, Version: 1})
	before := sha256Of(t, save)

	if _, err := Export(ExportOptions{SavePath: save, Dest: save}); err == nil {
		t.Fatal("导出位置就是当前存档时必须被拒绝")
	}
	if after := sha256Of(t, save); after != before {
		t.Fatal("被拒绝的导出不该动存档")
	}
}

// ---------- 导入 ----------

// TestImportReplacesSaveWithBackup 是导入的正面用例：替换成功、留下时间戳备份、
// 清掉旧库的 -wal/-shm、结论里有行数。
func TestImportReplacesSaveWithBackup(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "storage", "dfolan.sqlite3")
	os.MkdirAll(filepath.Dir(save), 0o755)
	seedSave(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	// 让旧库留下 -wal/-shm：导入必须把它们清掉，否则 SQLite 会按旧 WAL 恢复。
	oldWriter := openWriter(t, save)
	if _, err := oldWriter.Exec(`INSERT INTO characters(id,account_id,name) VALUES(9,1,'旧库残留')`); err != nil {
		oldWriter.Close()
		t.Fatalf("写旧库失败：%v", err)
	}
	oldWriter.Close()

	candidate := filepath.Join(t.TempDir(), "candidate.sqlite3")
	seedSave(t, candidate, saveFixture{Characters: 7, Accounts: 2, Version: 9})
	candidateSum := sha256Of(t, candidate)
	// 旧存档在"导入那一刻"的真实内容：关连接时 SQLite 会把刚才那笔 WAL 提交 checkpoint 进主文件，
	// 所以行数是 4 而不是 3（备份必须与之一致，见下）。
	oldRows := int64(4)
	if _, rows := stateOfForTest(t, save, "characters"); rows != oldRows {
		t.Fatalf("夹具前提不成立：旧存档应有 %d 个角色，实际 %d", oldRows, rows)
	}

	clock := time.Date(2026, 10, 6, 14, 3, 12, 0, time.Local)
	result, err := Import(ImportOptions{
		SavePath:  save,
		Candidate: candidate,
		Now:       func() time.Time { return clock },
	})
	if err != nil {
		t.Fatalf("导入失败：%v", err)
	}
	if !result.Verified {
		t.Fatal("导入结果必须标记为已复验")
	}
	if result.Characters != 7 || result.Accounts != 2 {
		t.Errorf("结论里的行数应是 7 角色 / 2 账号，实际 %d / %d", result.Characters, result.Accounts)
	}
	// ① 新存档与候选逐字节一致（同一份库）。
	if got := sha256Of(t, save); got != candidateSum {
		t.Fatalf("替换后的存档与候选文件不一致\n候选 %s\n实际 %s", candidateSum, got)
	}
	if version, rows := stateOfForTest(t, save, "characters"); version != 9 || rows != 7 {
		t.Fatalf("新存档读出 uv=%d rows=%d，want uv=9 rows=7", version, rows)
	}
	// ② 新存档必须能只读打开、完整性通过（导入后复验已经做过一次，这里再从外面看一眼）。
	if err := CheckCandidate(save, nil); err != nil {
		t.Fatalf("替换后的存档没通过候选校验：%v", err)
	}
	// ③ 覆盖前必须留下时间戳备份，且备份是**旧存档**的内容（4 个角色 / uv=5）。
	wantBackup := filepath.Join(dir, "storage", BackupDirName, "dfolan-20261006-140312.sqlite3")
	if result.Backup != wantBackup {
		t.Fatalf("备份路径应为 %s，实际 %s", wantBackup, result.Backup)
	}
	if version, rows := stateOfForTest(t, result.Backup, "characters"); version != 5 || rows != oldRows {
		t.Fatalf("备份应是旧存档（uv=5 rows=%d），实际 uv=%d rows=%d", oldRows, version, rows)
	}

	// ④ 目录形态的断言**放在最后**：上面每一次"只读打开一份库"（真实读取）都会让 SQLite 在
	// 库旁边补一个 -shm（读索引，无数据）。要断言"导入没有留下旧库的附属文件"，就得在所有
	// 读取动作之后再看 —— 否则测的是"我们读文件的方式"，而不是被测代码。
	//
	// 附属文件里**唯一**会带回旧数据的只有 -wal（与等价的 -journal）：它们有内容就说明
	// 旧库的事务日志还在，SQLite 下次打开会按它恢复。这两条是硬断言；-shm 只是共享内存
	// 索引（SQLite 自己会重建，留着不会带回旧数据），不在这里下断言。
	for _, suffix := range []string{"-wal", "-journal"} {
		if info, err := os.Stat(save + suffix); err == nil && info.Size() != 0 {
			t.Errorf("导入后不该还有旧库的 %s（%d 字节，会让 SQLite 按旧事务日志恢复）", suffix, info.Size())
		}
	}
	// ⑤ 不许留下临时文件（导入用的 .import-*.tmp 与还原用的 .restore.tmp）。
	for _, name := range entriesIn(t, filepath.Dir(save)) {
		if strings.Contains(name, ".tmp") {
			t.Errorf("导入后留下了临时文件：%s", name)
		}
	}
}

// TestImportRefusesInvalidCandidateUntouched 是"选错文件"的核心用例：
// 候选不合法时必须明确报错，且**当前存档逐字节不变**、备份目录都不该被建出来。
func TestImportRefusesInvalidCandidateUntouched(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "storage", "dfolan.sqlite3")
	os.MkdirAll(filepath.Dir(save), 0o755)
	seedSave(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	beforeSum := sha256Of(t, save)
	beforeSide := sidecarSizes(t, save)

	candidateDir := t.TempDir()
	good := filepath.Join(candidateDir, "good.sqlite3")
	seedSave(t, good, saveFixture{Characters: 7, Accounts: 2, Version: 9})

	cases := []struct {
		name string
		path string
		want string
	}{
		{"不是数据库", filepath.Join(candidateDir, "txt.sqlite3"), "文件头不符"},
		{"被截断的库", filepath.Join(candidateDir, "truncated.sqlite3"), ""},
		{"别的程序的库", filepath.Join(candidateDir, "foreign.sqlite3"), "不是本项目的 DFO 存档"},
		{"空文件", filepath.Join(candidateDir, "empty.sqlite3"), "0 字节"},
	}
	writeBytes(t, cases[0].path, []byte(strings.Repeat("hello", 500)))
	if data, err := os.ReadFile(good); err == nil {
		writeBytes(t, cases[1].path, data[:len(data)/2])
	}
	foreignSQLite(t, cases[2].path)
	writeBytes(t, cases[3].path, nil)

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			_, err := Import(ImportOptions{SavePath: save, Candidate: tc.path})
			if err == nil {
				t.Fatalf("%s 竟然被接受：导入这类文件会把玩家存档覆盖掉", tc.name)
			}
			if tc.want != "" && !strings.Contains(err.Error(), tc.want) {
				t.Errorf("拒绝理由应包含 %q，实际：%v", tc.want, err)
			}
			if got := sha256Of(t, save); got != beforeSum {
				t.Fatal("被拒绝的导入不许动当前存档（逐字节）")
			}
			assertSameSidecars(t, save, beforeSide)
			if names := entriesIn(t, filepath.Join(dir, "storage", BackupDirName)); len(names) != 0 {
				t.Fatalf("候选没通过校验时不该建备份目录里的任何文件：%v", names)
			}
		})
	}
}

// TestImportRefusesWhileSessionRunning 钉住"游戏在跑就绝不替换存档"：
// 必须先说"请先停止游戏"，且当前存档一个字节都不动。
func TestImportRefusesWhileSessionRunning(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	seedSave(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	before := sha256Of(t, save)
	candidate := filepath.Join(dir, "candidate.sqlite3")
	seedSave(t, candidate, saveFixture{Characters: 7, Accounts: 2, Version: 9})

	_, err := Import(ImportOptions{SavePath: save, Candidate: candidate, SessionRunning: true})
	if err == nil {
		t.Fatal("游戏在跑时必须拒绝导入")
	}
	if err.Error() != sessionRunningReason {
		t.Errorf("拒绝文案要与界面一致，实际：%v", err)
	}
	if got := sha256Of(t, save); got != before {
		t.Fatal("被拒绝的导入不许动当前存档")
	}
	if names := entriesIn(t, filepath.Join(dir, BackupDirName)); len(names) != 0 {
		t.Fatalf("被拒绝时不该留下备份：%v", names)
	}
}

// TestImportRestoresBackupWhenVerifyFails 覆盖最难自然构造的那条分支：
// 替换上去之后复验失败 ⇒ 必须把导入前的存档还原回来，并如实报告。
func TestImportRestoresBackupWhenVerifyFails(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	seedSave(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	// 还原的判据用**语义同一**（表结构 + 行数 + 逐行内容），不用"主文件 sha256 相等"：
	// 备份是 VACUUM INTO 写出来的重排副本，文件头里的写入计数与页布局都与原文件不同，
	// 拿字节比对只会得到一个永远红的用例，而它证明不了"玩家的数据回来了"。
	before := semanticSaveState(t, save)
	candidate := filepath.Join(dir, "candidate.sqlite3")
	seedSave(t, candidate, saveFixture{Characters: 7, Accounts: 2, Version: 9})

	// 替身：让第 4 次 Probe 失败 —— 那正好是"替换后的复验"。
	// 探测次序是固定的：① 候选校验 ② 当前存档状态 ③ 备份复验 ④ 临时副本校验 ⑤ 替换后复验
	//（第 ③ 与第 ④ 步都不改东西；当前存档不存在时少一次 ②，所以这里取的是 5）。
	db := &flakyProbe{SQLite: DefaultSQLite(), failOnCall: 5}
	_, err := Import(ImportOptions{SavePath: save, Candidate: candidate, DB: db})
	if err == nil {
		t.Fatal("复验失败时导入必须报错")
	}
	if !strings.Contains(err.Error(), "已还原导入前的存档") {
		t.Errorf("报错必须说明「已经还原了」，实际：%v", err)
	}
	if got := semanticSaveState(t, save); got != before {
		t.Fatalf("复验失败后必须把导入前的存档原样还原（表结构/行数/逐行内容都要一致）\n before %s\n after  %s", before, got)
	}
	if version, rows := stateOfForTest(t, save, "characters"); version != 5 || rows != 3 {
		t.Fatalf("还原后应是旧存档（uv=5 rows=3），实际 uv=%d rows=%d", version, rows)
	}
}

// flakyProbe 是只改一处行为的替身：第 failOnCall 次 Probe 报错，其余全部走真实实现。
// 用来模拟"新库在盘上读不出来"——这是自然构造不出来、但一旦发生就必须还原备份的分支。
type flakyProbe struct {
	SQLite
	failOnCall int
	calls      int
}

func (f *flakyProbe) Probe(path string) (Probe, error) {
	f.calls++
	if f.calls == f.failOnCall {
		return Probe{}, fmt.Errorf("（测试替身）模拟新库读不出来")
	}
	return f.SQLite.Probe(path)
}

// TestImportCreatesSaveWhenNoneExists 覆盖"服务端还没建库，玩家先把一份存档放进去"：
// 允许导入、不建备份、结论里说明为什么没有备份。
func TestImportCreatesSaveWhenNoneExists(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "storage", "dfolan.sqlite3")
	candidate := filepath.Join(dir, "candidate.sqlite3")
	seedSave(t, candidate, saveFixture{Characters: 4, Accounts: 1, Version: 2})
	candidateSum := sha256Of(t, candidate)

	result, err := Import(ImportOptions{SavePath: save, Candidate: candidate})
	if err != nil {
		t.Fatalf("存档不存在时导入应当成立：%v", err)
	}
	if result.Backup != "" || result.BackupNote == "" {
		t.Errorf("没有旧存档时要说明「无需备份」，实际 backup=%q note=%q", result.Backup, result.BackupNote)
	}
	if got := sha256Of(t, save); got != candidateSum {
		t.Fatal("新存档应与候选逐字节一致")
	}
	if version, rows := stateOfForTest(t, save, "characters"); version != 2 || rows != 4 {
		t.Fatalf("新存档读出 uv=%d rows=%d，want uv=2 rows=4", version, rows)
	}
}

// TestImportRefusesWhenCurrentSaveCorrupt 钉住"当前存档坏了就不许再覆盖"：
// 覆盖前必须先能把它备份出来，连读都读不动的时候继续覆盖只会把唯一的痕迹也弄丢。
func TestImportRefusesWhenCurrentSaveCorrupt(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	writeBytes(t, save, []byte(strings.Repeat("broken", 200)))
	before := sha256Of(t, save)
	candidate := filepath.Join(dir, "candidate.sqlite3")
	seedSave(t, candidate, saveFixture{Characters: 4, Accounts: 1, Version: 2})

	_, err := Import(ImportOptions{SavePath: save, Candidate: candidate})
	if err == nil {
		t.Fatal("当前存档不可读时必须拒绝导入")
	}
	if !strings.Contains(err.Error(), "当前存档不满足导入条件") {
		t.Errorf("拒绝理由要说清是当前存档的问题，实际：%v", err)
	}
	if got := sha256Of(t, save); got != before {
		t.Fatal("被拒绝的导入不许动当前存档")
	}
	if names := entriesIn(t, filepath.Join(dir, BackupDirName)); len(names) != 0 {
		t.Fatalf("被拒绝时不该留下备份：%v", names)
	}
}

// characterNames 只读读出角色名（按 id 排序），用来证明"快照里到底是哪几行"。
func characterNames(t *testing.T, path string) []string {
	t.Helper()
	db, err := openReadonly(path)
	if err != nil {
		t.Fatalf("只读打开 %s 失败：%v", path, err)
	}
	defer db.Close()
	rows, err := db.Query(`SELECT name FROM characters ORDER BY id`)
	if err != nil {
		t.Fatalf("读角色名失败：%v", err)
	}
	defer rows.Close()
	var out []string
	for rows.Next() {
		var name string
		if err := rows.Scan(&name); err != nil {
			t.Fatalf("扫描角色名失败：%v", err)
		}
		out = append(out, name)
	}
	if err := rows.Err(); err != nil {
		t.Fatalf("遍历角色名失败：%v", err)
	}
	sort.Strings(out)
	return out
}

// ---------- 工具 ----------
