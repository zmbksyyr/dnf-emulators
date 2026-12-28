package storage

// SQLite 档下任务 / 疲劳 / 技能 / 毕业这几条路径的端到端回归测试。
//
// 为什么要有它：这些路径的 SQLite 分支踩过好几个只有真跑才看得见的坑 ——
// `UPDATE ... FROM` 的目标别名必须写 AS、`unnest($n::int[])` 要换成 json_each、
// `DELETE ... USING` 要换成相关 EXISTS、疲劳那三个 DATE 列在 SQLite 侧是 ISO 文本、
// `max(used_at)` 聚合回来是整数微秒（不能直接扫进 time.Time）、`GREATEST` 要写 max()。
// 编译通过一条都验不出来，所以把「真跑一遍」留成回归测试。
//
// 库文件由 testdata/sqlite-schema.sql 建（真实存档的 sqlite_master 导出），
// 打开方式与 GM 一致（dbx.SQLiteDSN 的同一套参数）。

import (
	"context"
	"database/sql"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolauncher/gm/internal/dbx"

	_ "modernc.org/sqlite"
)

const (
	fixtureSchema = "testdata/sqlite-schema.sql"
	e2eIdentity   = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
	e2eRun        = "0123456789abcdef0123456789abcdef"
)

func TestSQLiteQuestFatiguePathEndToEnd(t *testing.T) {
	ctx := context.Background()
	dir := t.TempDir()
	path := filepath.Join(dir, "probe.db")
	raw, err := os.ReadFile(fixtureSchema)
	if err != nil {
		t.Fatalf("读服务端 SQLite 迁移失败: %v", err)
	}
	seed, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("seed open: %v", err)
	}
	defer seed.Close()
	if _, err = seed.Exec(string(raw)); err != nil {
		t.Fatalf("建 schema: %v", err)
	}
	if _, err = seed.Exec(`INSERT INTO accounts(username,development_only) VALUES('acc',1)`); err != nil {
		t.Fatalf("建账号: %v", err)
	}
	if _, err = seed.Exec(`INSERT INTO characters(account_id,wire_id,name,profession,create_request,config_version,state) VALUES(1,1,'hero',1,x'00',?,?)`,
		e2eIdentity, []byte(`{"level":70}`)); err != nil {
		t.Fatalf("建角色: %v", err)
	}

	st, err := Open(ctx, Config{Driver: "sqlite", SQLitePath: path})
	if err != nil {
		t.Fatalf("storage.Open(sqlite): %v", err)
	}
	defer st.Close()
	if st.Engine() != dbx.DriverSQLite {
		t.Fatalf("Engine=%s", st.Engine())
	}

	// 1. AcceptQuestGroups：独占读角色（去掉 FOR UPDATE）+ 接受任务
	out, err := st.AcceptQuestGroups(ctx, 1, 1, 100, e2eIdentity, 1, 99, nil, 5, "act-clear-v2")
	if err != nil {
		t.Fatalf("AcceptQuestGroups: %v", err)
	}
	if out.Status != "accepted" || out.Progress != 5 {
		t.Fatalf("AcceptQuestGroups 结果不对: %+v", out)
	}

	// 2. Quests + 归属校验
	list, err := st.Quests(ctx, 1, 1)
	if err != nil || len(list) != 1 || list[0].Progress != 5 {
		t.Fatalf("Quests: %v %+v", err, list)
	}
	if _, err = st.Quests(ctx, 2, 1); err == nil {
		t.Fatalf("Quests 应该拒绝别人的角色")
	}

	// 3. CompleteQuestObjective（UPDATE ... FROM，别名 AS）
	done, err := st.CompleteQuestObjective(ctx, 1, 1, 100, e2eIdentity, "act-clear-v2")
	if err != nil || !done {
		t.Fatalf("CompleteQuestObjective: %v done=%v", err, done)
	}
	done, err = st.CompleteQuestObjective(ctx, 1, 1, 100, e2eIdentity, "act-clear-v2")
	if err != nil || done {
		t.Fatalf("CompleteQuestObjective 第二次应因 progress=0 拒绝: %v done=%v", err, done)
	}

	// 4. RepairLegacyQuest（UPDATE ... FROM + CAS + JSON 审计）
	if _, err = seed.Exec(`INSERT INTO character_quests(character_id,quest_id,status,progress,config_version,progress_model) VALUES(1,150,'accepted',0,?,'legacy-zero')`, e2eIdentity); err != nil {
		t.Fatalf("种 legacy 任务: %v", err)
	}
	if err = st.RepairLegacyQuest(ctx, 1, 1, QuestState{ID: 150, Status: "accepted", Progress: 0, ConfigVersion: e2eIdentity, ProgressModel: "legacy-zero"}, 4, "act-clear-v2"); err != nil {
		t.Fatalf("RepairLegacyQuest: %v", err)
	}
	if err = st.RepairLegacyQuest(ctx, 1, 1, QuestState{ID: 150, Status: "accepted", Progress: 0, ConfigVersion: e2eIdentity, ProgressModel: "legacy-zero"}, 4, "act-clear-v2"); err == nil {
		t.Fatalf("RepairLegacyQuest 第二次应拒绝（CAS）")
	}

	// 5. RecordQuestMapClear（含事件去重 + 目标完成）
	if _, err = seed.Exec(`UPDATE character_quests SET progress=1 WHERE character_id=1 AND quest_id=100`); err != nil {
		t.Fatalf("置 progress=1: %v", err)
	}
	fresh, err := st.RecordQuestMapClear(ctx, 1, 1, e2eRun, 9001, e2eIdentity, "act-clear-v2", []uint16{100})
	if err != nil || !fresh {
		t.Fatalf("RecordQuestMapClear: %v fresh=%v", err, fresh)
	}
	fresh, err = st.RecordQuestMapClear(ctx, 1, 1, e2eRun, 9001, e2eIdentity, "act-clear-v2", []uint16{100})
	if err != nil || fresh {
		t.Fatalf("RecordQuestMapClear 重复通关应为 false: %v fresh=%v", err, fresh)
	}

	// 6. CommitQuestReward（独占读 + BLOB 回执 + now() 整数微秒）
	commit, err := st.CommitQuestReward(ctx, 1, 1, 100, e2eIdentity, "act-clear-v2", "reward-v1",
		func(c Character) (json.RawMessage, json.RawMessage, error) {
			state := json.RawMessage(`{"level":70,"gold":123}`)
			receipt := json.RawMessage(`{"gold":123}`)
			return state, receipt, nil
		})
	if err != nil || !commit.Applied {
		t.Fatalf("CommitQuestReward: %v applied=%v", err, commit.Applied)
	}
	commit, err = st.CommitQuestReward(ctx, 1, 1, 100, e2eIdentity, "act-clear-v2", "reward-v1",
		func(c Character) (json.RawMessage, json.RawMessage, error) {
			return nil, nil, nil
		})
	if err != nil || commit.Applied || !json.Valid(commit.Receipt) {
		t.Fatalf("CommitQuestReward 重放应直接回执: %v applied=%v receipt=%s", err, commit.Applied, commit.Receipt)
	}
	var completedAt *time.Time
	if err = seed.QueryRow(`SELECT completed_at FROM character_quests WHERE character_id=1 AND quest_id=100`).Scan(&completedAt); err != nil || completedAt == nil {
		t.Fatalf("completed_at 未写入: %v %v", err, completedAt)
	}

	// 7. ClearQuests（unnest -> json_each，参数换成 JSON 文本）
	n, err := st.ClearQuests(ctx, 1, 1, e2eIdentity, []uint16{200, 201})
	if err != nil || n != 2 {
		t.Fatalf("ClearQuests: %v n=%d", err, n)
	}
	n, err = st.ClearQuests(ctx, 1, 1, e2eIdentity, []uint16{200, 201})
	if err != nil || n != 0 {
		t.Fatalf("ClearQuests 重放应为 0: %v n=%d", err, n)
	}

	// 8. LoadFatigue / ConsumeRoomFatigue（DATE 文本 + max + RETURNING）
	fp, err := st.LoadFatigue(ctx, 1, 1, "2026-01-02", 50)
	if err != nil || fp.Day != "2026-01-02" || fp.Used != 0 || fp.Limit != 50 {
		t.Fatalf("LoadFatigue: %v %+v", err, fp)
	}
	fp, err = st.LoadFatigue(ctx, 1, 1, "2026-01-01", 50)
	if err != nil || fp.Day != "2026-01-02" {
		t.Fatalf("LoadFatigue 时钟回拨不该回退: %v %+v", err, fp)
	}
	fp, err = st.LoadFatigue(ctx, 1, 1, "2026-01-03", 50)
	if err != nil || fp.Day != "2026-01-03" || fp.Used != 0 {
		t.Fatalf("LoadFatigue 新一天应清零: %v %+v", err, fp)
	}
	charged, ok, err := st.ConsumeRoomFatigue(ctx, 1, 1, "2026-01-03", 50, e2eRun, 9001, 3)
	if err != nil || !ok || charged.Used != 3 || charged.UsedMax != 3 {
		t.Fatalf("ConsumeRoomFatigue: %v ok=%v %+v", err, ok, charged)
	}
	charged, ok, err = st.ConsumeRoomFatigue(ctx, 1, 1, "2026-01-03", 50, e2eRun, 9001, 3)
	if err != nil || ok {
		t.Fatalf("ConsumeRoomFatigue 同房间重试应为 false: %v ok=%v", err, ok)
	}

	// 9. RecoverFatigue（FILTER 计数 + max(used_at) 的微秒换算 + 冷却）
	recovered, fp, err := st.RecoverFatigue(ctx, 1, 1, e2eIdentity, FatigueRecovery{
		Day: "2026-01-03", Limit: 50, Amount: 7, Template: 77, DailyUses: 3, Cooldown: time.Hour, Now: time.Now().UTC(),
	}, func(c Character) (json.RawMessage, error) {
		return json.RawMessage(`{"level":70,"gold":123,"potions":9}`), nil
	})
	if err != nil || fp.Used != 0 {
		t.Fatalf("RecoverFatigue: %v %+v", err, fp)
	}
	if !strings.Contains(string(recovered.State), "potions") {
		t.Fatalf("RecoverFatigue 没写回角色状态: %s", recovered.State)
	}
	// 再扣一次疲劳，然后立刻恢复：应当命中冷却（这条判断依赖 max(used_at) 的微秒换算）
	if _, _, err = st.ConsumeRoomFatigue(ctx, 1, 1, "2026-01-03", 50, e2eRun, 9002, 5); err != nil {
		t.Fatalf("第二次 ConsumeRoomFatigue: %v", err)
	}
	if _, _, err = st.RecoverFatigue(ctx, 1, 1, e2eIdentity, FatigueRecovery{
		Day: "2026-01-03", Limit: 50, Amount: 7, Template: 77, DailyUses: 3, Cooldown: time.Hour, Now: time.Now().UTC(),
	}, func(c Character) (json.RawMessage, error) {
		return json.RawMessage(`{"level":70,"gold":123,"potions":9}`), nil
	}); err == nil || !strings.Contains(err.Error(), "cooldown") {
		t.Fatalf("RecoverFatigue 第二次应命中冷却: %v", err)
	}

	// 10. GraduateOdyssey（独占读 + now() 两处 + DO UPDATE ... WHERE）
	if _, err = seed.Exec(`INSERT INTO character_events(character_id,event_key,config_version,model,outcome) VALUES(1,'odyssey-complete-reward-v1',?,'m',?)`,
		e2eIdentity, []byte(`{}`)); err != nil {
		t.Fatalf("种毕业奖励事件: %v", err)
	}
	role, graduated, err := st.GraduateOdyssey(ctx, 1, 1, e2eIdentity, func(c Character) (json.RawMessage, []uint32, error) {
		return json.RawMessage(`{"level":70,"gold":123,"graduated":true}`), []uint32{300}, nil
	})
	if err != nil || !graduated {
		t.Fatalf("GraduateOdyssey: %v graduated=%v", err, graduated)
	}
	if !strings.Contains(string(role.State), "graduated") {
		t.Fatalf("GraduateOdyssey 没写回状态: %s", role.State)
	}
	role2, graduated, err := st.GraduateOdyssey(ctx, 1, 1, e2eIdentity, func(c Character) (json.RawMessage, []uint32, error) {
		return nil, nil, nil
	})
	if err != nil || graduated {
		t.Fatalf("GraduateOdyssey 第二次应为幂等 false: %v graduated=%v %+v", err, graduated, role2)
	}
	var gradCompleted *time.Time
	if err = seed.QueryRow(`SELECT completed_at FROM character_quests WHERE character_id=1 AND quest_id=300`).Scan(&gradCompleted); err != nil || gradCompleted == nil {
		t.Fatalf("毕业任务 completed_at 未写入: %v %v", err, gradCompleted)
	}

	// 11. CommitSkillLocks（事件回执幂等 + 集合重建）
	locks, applied, err := st.CommitSkillLocks(ctx, 1, 1, "skill-key-1", "skill-model-1", func(current []uint16) ([]uint16, error) {
		return []uint16{3, 5}, nil
	})
	if err != nil || !applied || len(locks) != 2 {
		t.Fatalf("CommitSkillLocks: %v applied=%v %v", err, applied, locks)
	}
	locks, applied, err = st.CommitSkillLocks(ctx, 1, 1, "skill-key-1", "skill-model-1", func(current []uint16) ([]uint16, error) {
		return []uint16{9}, nil
	})
	if err != nil || applied || len(locks) != 2 {
		t.Fatalf("CommitSkillLocks 重放应幂等: %v applied=%v %v", err, applied, locks)
	}
	stored, err := st.SkillLocks(ctx, 1)
	if err != nil || len(stored) != 2 {
		t.Fatalf("SkillLocks: %v %v", err, stored)
	}

	// 12. AbandonQuest（DELETE ... USING -> 相关 EXISTS）
	if _, err = st.AcceptQuestGroups(ctx, 1, 1, 400, e2eIdentity, 1, 99, nil, 0, "act-clear-v2"); err != nil {
		t.Fatalf("接受 400: %v", err)
	}
	if err = st.AbandonQuest(ctx, 1, 1, 400); err != nil {
		t.Fatalf("AbandonQuest: %v", err)
	}
	if err = st.AbandonQuest(ctx, 1, 1, 400); err == nil {
		t.Fatalf("AbandonQuest 第二次应报错（已不在进行中）")
	}
	if err = st.AbandonQuest(ctx, 2, 1, 300); err == nil {
		t.Fatalf("AbandonQuest 不该放过别人的角色")
	}

	t.Log("SQLite 档任务/疲劳/技能/毕业路径端到端通过")
}
