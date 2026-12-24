// localguard_test.go —— 本地改动保护（localguard.go）的守门用例。
//
// 要钉住的是业主 2026-10-06 那条口径：「我本地修改的更新的需要保留」。现场的形状是
// 19:50 那次同步把 98 个上游**没改动过**的服务端文件整份改回上游版本，树里的交付包改动
// （巴卡尔团本 / 调律倍率 …）一起被抹掉，紧接着强制编译失败。
package update

import (
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

// seedAppliedLedgerFiles 把"这些内容都是启动器上一次同步写下来的"记进应用台账。
//
// 大多数"照常更新"的用例都要它以**最贴近现实**的方式成立：本地那份内容不是天上掉下来的，
// 而是上一次同步写下的（台账 files 段）。没有它，判据就只能去问基线清单 —— 那条路
// 在用例里要么得铺 baseFiles，要么落在"判不出 ⇒ 保守放过"上。
func seedAppliedLedgerFiles(t *testing.T, root string, files map[string]string) {
	t.Helper()
	lg := appliedLedger{Files: map[string]string{}, Keep: map[string]string{}}
	for rel, content := range files {
		lg.Files[rel] = blobSHA([]byte(content))
	}
	if err := saveAppliedLedger(root, lg); err != nil {
		t.Fatalf("铺垫应用台账失败：%v", err)
	}
}

// 现场形状：本地**自建**的文件（基线里没有它），上游本次提交删除它 —— 上游删的是它清单里
// 没有的文件，谈不上"两边都改"，必须原样留着并如实报出来；同一轮里真正缺的文件照常补齐。
func TestLocalEditIsPreservedAndReported(t *testing.T) {
	const wip = "server/work/dfo-lan/wip.go"
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "chore: 删掉本地自建 wip.go")},
		diffs: []map[string]any{
			{"new_path": wip, "old_path": wip, "deleted_file": true},
			{"new_path": "server/work/dfo-lan/missing.go", "old_path": "server/work/dfo-lan/missing.go", "new_file": true},
		},
		files: map[string]string{
			"server/work/dfo-lan/missing.go": "package dungeon",
		},
		// baseFiles 留空：基线树里没有 wip.go（本地自建，非"两边都改"）。
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	writeFile(t, root, wip, "package dungeon // 本地自建文件")

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if len(res.Files) != 2 {
		t.Fatalf("清单应当含这两个文件：%+v", res.Files)
	}

	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if got := readLive(t, root, wip); got != "package dungeon // 本地自建文件" {
		t.Fatalf("本地改动必须原样留着，实际 %q", got)
	}
	if got := readLive(t, root, "server/work/dfo-lan/missing.go"); got != "package dungeon" {
		t.Fatalf("真正缺的文件应当照常补齐，实际 %q", got)
	}
	if out.Deleted != 0 || out.Added != 1 {
		t.Fatalf("计数应当只算真正写下去的那一个：%+v", out)
	}
	if len(out.Preserved) != 1 || out.Preserved[0].Path != wip || out.Preserved[0].Action != ActionDelete {
		t.Fatalf("应当如实报出被放过的文件：%+v", out.Preserved)
	}
	if len(out.Aligned) != 0 {
		t.Fatalf("非冲突的本地自建文件不该进对齐清单：%+v", out.Aligned)
	}

	// 报告落盘：业主一眼看得出这一次放过了什么、为什么。
	data, err := os.ReadFile(PreservedReportPath(root))
	if err != nil {
		t.Fatalf("放过清单应当落盘：%v", err)
	}
	var rep preservedReport
	if err := json.Unmarshal(data, &rep); err != nil {
		t.Fatalf("报告解析失败：%v", err)
	}
	if rep.Count != 1 || len(rep.Files) != 1 || rep.Files[0].Path != wip || rep.Files[0].Reason == "" {
		t.Fatalf("报告内容不符：%+v", rep)
	}
	if rep.ForceEnv != ForceEnv {
		t.Fatalf("报告应当写明强制开关的名字：%+v", rep)
	}

	// 台账里同时留下"这份本地内容已判定为本地改动"的指纹（下次不必再问基线）。
	lg := loadAppliedLedger(root)
	if lg.Keep[wip] == "" {
		t.Fatalf("台账 keep 段应当记下这份本地内容：%+v", lg)
	}
}

// 台账说"这份是我们上次写下的" ⇒ 没人动过 ⇒ 照常更新（这是本地改动保护的正常路径，
// 也是它不额外打接口的关键）。
func TestAppliedLedgerLetsUpdateThrough(t *testing.T) {
	const rel = "server/work/dfo-lan/a.go"
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "fix(server): 改动")},
		diffs:     []map[string]any{{"new_path": rel, "old_path": rel}},
		files:     map[string]string{rel: "package a // v2"},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	writeFile(t, root, rel, "package a // v1")
	seedAppliedLedgerFiles(t, root, map[string]string{rel: "package a // v1"})

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Updated != 1 || len(out.Preserved) != 0 {
		t.Fatalf("台账认下的文件应当照常更新：%+v", out)
	}
	if got := readLive(t, root, rel); got != "package a // v2" {
		t.Fatalf("内容应当更新到上游版本，实际 %q", got)
	}
	// 台账随更新推进：现在记的是"v2 这份是我们写的"。
	lg := loadAppliedLedger(root)
	if lg.Files[rel] != blobSHA([]byte("package a // v2")) {
		t.Fatalf("台账应当记下这次写下的内容：%+v", lg.Files)
	}
	if _, ok := lg.Keep[rel]; ok {
		t.Fatalf("写完的内容不该再算本地改动：%+v", lg.Keep)
	}
}

// 没有台账、但本地内容**就是基线那一份**（本特性上线后的第一次同步，或这台机器从没同步过
// 这个文件）⇒ 问一次基线清单，认定"是同步下来的原样" ⇒ 照常更新。
func TestBaselineContentLetsUpdateThrough(t *testing.T) {
	const rel = "server/work/dfo-lan/a.go"
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "fix(server): 改动")},
		diffs:     []map[string]any{{"new_path": rel, "old_path": rel}},
		files:     map[string]string{rel: "package a // v2"},
		baseFiles: map[string]string{rel: "package a // v1"},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	writeFile(t, root, rel, "package a // v1")

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Updated != 1 || len(out.Preserved) != 0 {
		t.Fatalf("与基线内容一致的文件应当照常更新：%+v", out)
	}
}

// 上游删掉了某个文件、本地那份却被人改过 ⇒ 两边都改（基线里有它、上游本次删它、本地也改了）：
// 保留本地版会让上游引用方与本地旧内容混装，按冲突对齐语义跟随上游删除；本地版在落地前已
// 整体备份进 update-backup/<时间戳>/，可找回。这是 21:05 实测编译失败同一条判据的删除形态。
func TestLocalDeleteConflictIsAlignedAndBackedUp(t *testing.T) {
	const rel = "server/work/dfo-lan/old.txt"
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "chore: 删掉 old.txt")},
		diffs:     []map[string]any{{"new_path": rel, "old_path": rel, "deleted_file": true}},
		files:     map[string]string{},
		baseFiles: map[string]string{rel: "上游原样\n"},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	writeFile(t, root, rel, "本地改过的内容\n")

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Deleted != 1 || len(out.Aligned) != 1 || out.Aligned[0] != rel || len(out.Preserved) != 0 {
		t.Fatalf("冲突删除应对齐上游（删除）并如实报出：%+v", out)
	}
	if fileExists(filepath.Join(root, filepath.FromSlash(rel))) {
		t.Fatal("冲突文件应对齐上游：该删除的文件应被删掉")
	}
	// 本地版在落地前已整体备份（out.Backup），可找回。
	if out.Backup == "" {
		t.Fatal("应有备份目录")
	}
	if !fileExists(filepath.Join(out.Backup, filepath.FromSlash(rel))) {
		t.Fatalf("备份里应有本地版：%s", out.Backup)
	}
	if got := readLive(t, out.Backup, rel); got != "本地改过的内容\n" {
		t.Fatalf("备份内容应为冲突文件的本地版，实际 %q", got)
	}
}

// 上游本次提交改了 wip、本地也改了 wip ⇒ 两边都改：保留本地版会新旧混装、编译失败（例：
// 上游新增常量并让其它文件引用，本地旧版没定义它 —— 21:05 实测 MoonRewardMaxRows 就是
// 这个形状）。按冲突对齐语义跟随上游目标；本地版在落地前整体备份，可找回。
func TestLocalUpdateConflictIsAlignedAndBackedUp(t *testing.T) {
	const wip = "server/work/dfo-lan/internal/dungeon/wip.go"
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "fix(server): 上游改动")},
		diffs: []map[string]any{
			{"new_path": wip, "old_path": wip},
			{"new_path": "server/work/dfo-lan/missing.go", "old_path": "server/work/dfo-lan/missing.go", "new_file": true},
		},
		files: map[string]string{
			wip:                              "package dungeon // 上游版本",
			"server/work/dfo-lan/missing.go": "package dungeon",
		},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	writeFile(t, root, wip, "package dungeon // 本地交付包改动")

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if len(res.Files) != 2 {
		t.Fatalf("清单应当含这两个文件：%+v", res.Files)
	}

	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if got := readLive(t, root, wip); got != "package dungeon // 上游版本" {
		t.Fatalf("冲突文件应对齐上游目标，实际 %q", got)
	}
	if got := readLive(t, root, "server/work/dfo-lan/missing.go"); got != "package dungeon" {
		t.Fatalf("真正缺的文件应当照常补齐，实际 %q", got)
	}
	if out.Updated != 1 || out.Added != 1 {
		t.Fatalf("计数应当只算真正写下去的文件：%+v", out)
	}
	if len(out.Aligned) != 1 || out.Aligned[0] != wip {
		t.Fatalf("应当如实报出对齐的冲突文件：%+v", out.Aligned)
	}
	if len(out.Preserved) != 0 {
		t.Fatalf("冲突文件不该进保留清单：%+v", out.Preserved)
	}
	// 本地版在落地前已整体备份（out.Backup），可找回。
	if out.Backup == "" {
		t.Fatal("应有备份目录")
	}
	if !fileExists(filepath.Join(out.Backup, filepath.FromSlash(wip))) {
		t.Fatalf("备份里应有冲突文件的本地版：%s", out.Backup)
	}
	if got := readLive(t, out.Backup, wip); got != "package dungeon // 本地交付包改动" {
		t.Fatalf("备份内容应为冲突文件的本地版，实际 %q", got)
	}
	// 台账随对齐推进：wip 现在记的是上游内容（不再算本地改动）。
	lg := loadAppliedLedger(root)
	if lg.Files[wip] != blobSHA([]byte("package dungeon // 上游版本")) {
		t.Fatalf("台账应当记下对齐后的内容：%+v", lg.Files)
	}
	if _, ok := lg.Keep[wip]; ok {
		t.Fatalf("对齐后的文件不该留在 keep 段：%+v", lg.Keep)
	}
	// 报告落盘：aligned 段写清本次对齐了哪些文件（编译失败排查时一眼可见）。
	data, err := os.ReadFile(PreservedReportPath(root))
	if err != nil {
		t.Fatalf("报告应当落盘：%v", err)
	}
	var rep preservedReport
	if err := json.Unmarshal(data, &rep); err != nil {
		t.Fatalf("报告解析失败：%v", err)
	}
	if len(rep.Aligned) != 1 || rep.Aligned[0] != wip {
		t.Fatalf("报告 aligned 段不符：%+v", rep)
	}
}

// 强制对齐上游（Options.Force / DFO_UPDATE_FORCE=1）：本地改动照旧被覆盖，这是留给
// "我知道我在做什么"的口子。
func TestForceOverwritesLocalEdit(t *testing.T) {
	const rel = "server/work/dfo-lan/a.go"
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "fix(server): 改动")},
		diffs:     []map[string]any{{"new_path": rel, "old_path": rel}},
		files:     map[string]string{rel: "package a // v2"},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	writeFile(t, root, rel, "package a // 本地改动")

	// 环境变量这条路（界面上还没有开关，应急用）。
	t.Setenv(ForceEnv, "1")
	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Updated != 1 || len(out.Preserved) != 0 {
		t.Fatalf("强制对齐时不该放过任何文件：%+v", out)
	}
	if got := readLive(t, root, rel); got != "package a // v2" {
		t.Fatalf("强制对齐后应当是上游内容，实际 %q", got)
	}
	// 强制之后台账必须跟上：写着"这份 v2 是启动器写的"。
	lg := loadAppliedLedger(root)
	if lg.Files[rel] != blobSHA([]byte("package a // v2")) {
		t.Fatalf("强制对齐之后台账应当记下写下的内容：%+v", lg.Files)
	}
}

// 上游**没有新提交**（基线 == 目标）时，清单里的每一条差异都只可能是本地改动 ⇒ 必须全部保留，
// 一条都不许对齐上游。
//
// 这条是 2026-10-10 21:19 那次现场的直接回归：本机服务端源码由业主自己维护（42 个文件有本地
// 改动），同步时基线正好等于目标（0 个新提交），于是清单 42 条全是本地改动，却被当成
// "两边都改"整份覆盖回上游版本 —— 本地新增的定义（`EquipmentCraftFailure` 等）丢了、
// 引用方还在，go build 直接 undefined，形成"更新之后必然编译失败"。
//
// 判据不能靠清单里的 action 反推（tree 全量对账分不清"上游改了"和"本地改了"），
// 只能看上游这次提交自己动过什么（CheckResult.UpstreamTouched，取自 compare）。
func TestNoUpstreamCommitsKeepsLocalEdits(t *testing.T) {
	const wip = "server/work/dfo-lan/internal/character/skill_tree.go"
	// 基线 == 远端 ⇒ 走"已是最新"分支：清单来自 tree 全量对账，不含任何"上游本次改动"。
	const sha = "d80919db087ec512dde6434321c71cb45e2affee"
	m := &mockGitLab{
		latestSHA: sha,
		// 分支上要有提交，latestCommit 才解得出远端 SHA；这里让它就等于基线 SHA。
		commits: []map[string]any{commit(sha, "chore(server): 已经是最新")},
		files:   map[string]string{wip: "package character // 上游版本\n"},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", sha); err != nil {
		t.Fatal(err)
	}
	const local = "package character // 业主本地开发版本\n"
	writeFile(t, root, wip, local)

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	// 上游没动过任何文件 ⇒ 判据集合必须为空（这才是"没有冲突"的根据）。
	if len(res.UpstreamTouched) != 0 {
		t.Fatalf("上游没有新提交时不应有上游本次改动记录：%+v", res.UpstreamTouched)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	// 本地改动必须原样留着：不得被上游覆盖。
	if got := readLive(t, root, wip); got != local {
		t.Fatalf("上游没有新提交时不得覆盖本地改动，实际 %q", got)
	}
	if len(out.Aligned) != 0 {
		t.Fatalf("上游没有新提交时不该有任何对齐文件：%+v", out.Aligned)
	}
	if len(out.Preserved) != 1 || out.Preserved[0].Path != wip {
		t.Fatalf("本地改动应被如实放过并报出：%+v", out.Preserved)
	}
}

// 第二轮：上一轮放过（或正常更新）之后，本地再被改一次 —— 台账的 keep 段认得出"还是同一份
// 本地内容"，不再去问基线清单；改过之后（第三轮）内容变了，才回去问基线。
func TestKeepLedgerAvoidsRepeatedBaselineLookups(t *testing.T) {
	const rel = "server/work/dfo-lan/a.go"
	root := t.TempDir()
	writeFile(t, root, rel, "本地改动 A")
	seedAppliedLedgerFiles(t, root, map[string]string{rel: "上游 v1"})

	guard := newLocalGuard(root)
	ours, reason := guard.ours(context.Background(), nil, API{}, "aaaaaaaa", rel,
		filepath.Join(root, filepath.FromSlash(rel)))
	if ours || reason != reasonLocalEdit {
		t.Fatalf("台账 files 与本地不一致就应当判成本地改动：ours=%v reason=%q", ours, reason)
	}
	if guard.treeDone {
		t.Fatal("台账已经能判定时不该去问基线清单（那是额外一整棵树的分页请求）")
	}

	// 同一份内容再判一次（keep 段已记下它）：仍然放过，而且仍然不问基线。
	lg := loadAppliedLedger(root)
	lg.Keep[rel] = blobSHA([]byte("本地改动 A"))
	if err := saveAppliedLedger(root, lg); err != nil {
		t.Fatal(err)
	}
	guard2 := newLocalGuard(root)
	ours, reason = guard2.ours(context.Background(), nil, API{}, "aaaaaaaa", rel,
		filepath.Join(root, filepath.FromSlash(rel)))
	if ours || reason != reasonLocalEdit {
		t.Fatalf("keep 段认下的内容应当直接放过：ours=%v reason=%q", ours, reason)
	}
	if guard2.treeDone {
		t.Fatal("keep 段命中时同样不该去问基线清单")
	}
}
