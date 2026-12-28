package savestore

// delete_test.go 是「删除存档」的集成测试。
//
// 这一组用例守的是一条底线：**删除永远是"先备份、后移除"**，任何一步不成立就什么都不删。
// 所以每个用例除了"删掉了没有"，都还要断言"备份在不在、备份能不能打开"。

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// TestDeleteRemovesSaveKeepsVerifiedBackup 是删除的正面用例：
// 活存档与它的 -wal/-shm 一起消失，备份留在 backup 目录里且**可读、内容完整**。
func TestDeleteRemovesSaveKeepsVerifiedBackup(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "storage", "dfolan.sqlite3")
	os.MkdirAll(filepath.Dir(save), 0o755)
	seedSave(t, save, saveFixture{Characters: 5, Accounts: 2, Version: 7})
	// 造出 -wal/-shm（删除必须把它们一起带走，否则新库会被旧 WAL 恢复）。
	writer := openWriter(t, save)
	if _, err := writer.Exec(`INSERT INTO characters(id,account_id,name) VALUES(99,1,'未 checkpoint 的角色')`); err != nil {
		writer.Close()
		t.Fatalf("写库失败：%v", err)
	}
	writer.Close()
	// 删除那一刻的真实内容：关连接时 SQLite 会把 WAL 里那笔提交 checkpoint 进主文件，
	// 所以备份里应当是 6 个角色（备份必须与删除前的存档一致，见下）。
	beforeRows := int64(6)
	if _, rows := stateOfForTest(t, save, "characters"); rows != beforeRows {
		t.Fatalf("夹具前提不成立：删除前应有 %d 个角色，实际 %d", beforeRows, rows)
	}

	clock := time.Date(2026, 10, 6, 14, 3, 12, 0, time.Local)
	result, err := Delete(DeleteOptions{
		SavePath: save,
		Confirm:  true,
		Now:      func() time.Time { return clock },
	})
	if err != nil {
		t.Fatalf("删除失败：%v", err)
	}
	if !result.Deleted {
		t.Fatal("应当报告删除成功")
	}

	// ① 活存档与附属文件都不在了。
	if _, err := os.Stat(save); !os.IsNotExist(err) {
		t.Fatalf("存档主文件应当已被删除，实际 err=%v", err)
	}
	for _, suffix := range []string{"-wal", "-shm", "-journal"} {
		if _, err := os.Stat(save + suffix); !os.IsNotExist(err) {
			t.Errorf("附属文件 %s 应当已被删除，实际 err=%v", suffix, err)
		}
	}
	// ② 备份在约定的位置，文件名带 -deleted 与时间戳。
	wantBackup := filepath.Join(dir, "storage", BackupDirName, "dfolan-deleted-20261006-140312.sqlite3")
	if result.Backup != wantBackup {
		t.Fatalf("备份路径应为 %s，实际 %s", wantBackup, result.Backup)
	}
	if result.BackupSize == 0 || result.Size == 0 {
		t.Errorf("结论里要有被删存档与备份的大小：%+v", result)
	}
	// ③ 备份必须**能打开、完整性自检通过、认得出是本项目存档**，且内容是删除前的存档。
	if err := CheckCandidate(result.Backup, nil); err != nil {
		t.Fatalf("备份必须是一份可用的存档（否则删除就等于销毁）：%v", err)
	}
	if version, rows := stateOfForTest(t, result.Backup, "characters"); version != 7 || rows != beforeRows {
		t.Fatalf("备份应是删除前的存档（uv=7 rows=%d），实际 uv=%d rows=%d", beforeRows, version, rows)
	}
	// ④ 结论里必须带上备份路径（界面与日志都靠它告诉玩家"东西还在"）。
	if !strings.Contains(result.Message, result.Backup) {
		t.Errorf("结论文案里必须出现备份路径，实际：%s", result.Message)
	}
}

// TestDeleteRequiresConfirm 钉住"没有显式确认就绝不删"：
// 缺 confirm 时拒绝，且存档逐字节不变、备份目录都不该被碰。
func TestDeleteRequiresConfirm(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	// 用"已 checkpoint 的稳定夹具"：下面要拿主文件 sha256 断言逐字节不变。
	writeAndCheckpoint(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	before := sha256Of(t, save)
	beforeSide := sidecarSizes(t, save)

	_, err := Delete(DeleteOptions{SavePath: save})
	if err == nil {
		t.Fatal("没有 confirm 时必须拒绝删除")
	}
	if !strings.Contains(err.Error(), "显式确认") {
		t.Errorf("拒绝理由要说清「需要显式确认」，实际：%v", err)
	}
	if got := sha256Of(t, save); got != before {
		t.Fatal("被拒绝的删除不许动存档")
	}
	assertSameSidecars(t, save, beforeSide)
	if names := entriesIn(t, filepath.Join(dir, BackupDirName)); len(names) != 0 {
		t.Fatalf("被拒绝时不该留下任何备份：%v", names)
	}
}

// TestDeleteRefusesWhileSessionRunning 钉住"游戏在跑绝不删"。
func TestDeleteRefusesWhileSessionRunning(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	seedSave(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	before := sha256Of(t, save)

	_, err := Delete(DeleteOptions{SavePath: save, Confirm: true, SessionRunning: true})
	if err == nil {
		t.Fatal("游戏在跑时必须拒绝删除")
	}
	if err.Error() != sessionRunningReason {
		t.Errorf("拒绝文案要与界面一致，实际：%v", err)
	}
	if got := sha256Of(t, save); got != before {
		t.Fatal("被拒绝的删除不许动存档")
	}
	if names := entriesIn(t, filepath.Join(dir, BackupDirName)); len(names) != 0 {
		t.Fatalf("被拒绝时不该留下备份：%v", names)
	}
}

// TestDeleteMissingSaveIsNoop 钉住"本来就没有存档"是一次**成功的空操作**（不是错误）：
// 重复点删除不该报错，界面照实说"无需删除"。
func TestDeleteMissingSaveIsNoop(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")

	result, err := Delete(DeleteOptions{SavePath: save, Confirm: true})
	if err != nil {
		t.Fatalf("没有存档时不该报错：%v", err)
	}
	if result.Deleted {
		t.Error("没有存档时不该报告「已删除」")
	}
	if !strings.Contains(result.Message, "无需删除") {
		t.Errorf("文案要说清现在没有存档，实际：%s", result.Message)
	}
	if result.Backup != "" {
		t.Errorf("没有存档时不该产生备份，实际 %s", result.Backup)
	}
}

// TestDeleteAbortsWhenSnapshotFails 钉住"备份做不出来就不删"：
// 快照失败时必须中止，存档一个字节都不能动。这是"唯一一份存档"的最后一道保险。
func TestDeleteAbortsWhenSnapshotFails(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	seedSave(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	before := sha256Of(t, save)

	db := &failingSnapshot{SQLite: DefaultSQLite()}
	result, err := Delete(DeleteOptions{SavePath: save, Confirm: true, DB: db})
	if err == nil {
		t.Fatal("备份失败时必须中止删除")
	}
	if !strings.Contains(err.Error(), "删除前备份失败") || !strings.Contains(err.Error(), "存档未动") {
		t.Errorf("拒绝理由要说明是备份失败、且存档未动，实际：%v", err)
	}
	if result.Backup != "" {
		t.Errorf("快照失败时不该留下备份记录，实际 %s", result.Backup)
	}
	if _, err := os.Stat(save); err != nil {
		t.Fatalf("存档必须还在：%v", err)
	}
	if got := sha256Of(t, save); got != before {
		t.Fatal("快照失败时存档必须逐字节不变")
	}
	if names := entriesIn(t, filepath.Join(dir, BackupDirName)); len(names) != 0 {
		t.Fatalf("快照失败时不该留下半个备份：%v", names)
	}
}

// TestDeleteAbortsWhenBackupUnreadable 覆盖"快照写出来了、但复验打不开"这一档：
// 同样中止删除（一份读不出来的备份等于没有备份）。
func TestDeleteAbortsWhenBackupUnreadable(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	seedSave(t, save, saveFixture{Characters: 3, Accounts: 1, Version: 5})
	before := sha256Of(t, save)

	db := &brokenBackup{SQLite: DefaultSQLite()}
	_, err := Delete(DeleteOptions{SavePath: save, Confirm: true, DB: db})
	if err == nil {
		t.Fatal("备份复验失败时必须中止删除")
	}
	if !strings.Contains(err.Error(), "删除前备份复验未通过") {
		t.Errorf("拒绝理由要说明是备份复验没过，实际：%v", err)
	}
	if got := sha256Of(t, save); got != before {
		t.Fatal("备份复验失败时存档必须逐字节不变")
	}
	if names := entriesIn(t, filepath.Join(dir, BackupDirName)); len(names) != 0 {
		t.Fatalf("复验失败的备份必须被清掉（不能留一份读不出来的「备份」）：%v", names)
	}
}

// TestDeleteRefusesCorruptSave 钉住"存档坏了也不许删"：读不动就没有备份，没有备份就不能删。
func TestDeleteRefusesCorruptSave(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	writeBytes(t, save, []byte(strings.Repeat("broken", 200)))
	before := sha256Of(t, save)

	_, err := Delete(DeleteOptions{SavePath: save, Confirm: true})
	if err == nil {
		t.Fatal("当前存档不可读时必须拒绝删除")
	}
	if !strings.Contains(err.Error(), "不可删除") {
		t.Errorf("拒绝理由要说清原因，实际：%v", err)
	}
	if got := sha256Of(t, save); got != before {
		t.Fatal("被拒绝的删除不许动存档")
	}
}

// TestDeleteZeroByteSaveIsRemoved 覆盖"0 字节的空文件"这一档：
// 它没有任何可失去的数据，确认后直接移除并如实说明（不给它编一份备份）。
func TestDeleteZeroByteSaveIsRemoved(t *testing.T) {
	dir := t.TempDir()
	save := filepath.Join(dir, "dfolan.sqlite3")
	writeBytes(t, save, nil)

	result, err := Delete(DeleteOptions{SavePath: save, Confirm: true})
	if err != nil {
		t.Fatalf("删除 0 字节文件不该失败：%v", err)
	}
	if !result.Deleted || !strings.Contains(result.Message, "0 字节") {
		t.Errorf("应说明这是 0 字节文件并已移除，实际 %+v", result)
	}
	if _, err := os.Stat(save); !os.IsNotExist(err) {
		t.Fatal("0 字节文件应当已被移除")
	}
}

// failingSnapshot 是只让 Snapshot 失败的替身（模拟"备份做不出来"）。
type failingSnapshot struct{ SQLite }

func (f *failingSnapshot) Snapshot(src, dst string) error {
	return fmt.Errorf("（测试替身）模拟快照失败")
}

// brokenBackup 让"备份文件"读不出来：对 backup 目录下的文件返回一个假的坏库。
//
// 做法：让 Snapshot 正常写出快照，但随后把那个文件改成垃圾内容 —— 复验（CheckCandidate）
// 就会在文件头那一道被拦住。
type brokenBackup struct{ SQLite }

func (f *brokenBackup) Snapshot(src, dst string) error {
	if err := f.SQLite.Snapshot(src, dst); err != nil {
		return err
	}
	return os.WriteFile(dst, []byte(strings.Repeat("garbage", 100)), 0o600)
}
