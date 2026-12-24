package aradpass

import "testing"

// 任务经验口径（源里 `<序号> <键> <次数> <经验>`）：
// 次数是"要重复多少次"，经验是**做满那一次**给一次；计数**按天**清零；当天上限封顶。
func TestRecordMissionExpRules(t *testing.T) {
	c := loadFixture(t)
	day := "2026-04-05"

	// `[season mission] 2 disjoint 100 800`：100 次才给 800。
	st := State{Version: stateVersion}
	st, got := st.RecordMission(c, day, MissionTrackSeason, 2, 99)
	if got != 0 {
		t.Fatalf("未做满不应给经验，得到 %d", got)
	}
	if st.MissionCount(MissionTrackSeason, 2) != 99 {
		t.Fatalf("计数 = %d", st.MissionCount(MissionTrackSeason, 2))
	}
	st, got = st.RecordMission(c, day, MissionTrackSeason, 2, 1)
	if got != 800 || st.Exp != 800 || st.DailyExp != 800 {
		t.Fatalf("做满应给 800：got=%d exp=%d daily=%d", got, st.Exp, st.DailyExp)
	}
	// 再做同一条：当天已发过，不再给经验（计数封顶在目标次数）。
	st, got = st.RecordMission(c, day, MissionTrackSeason, 2, 50)
	if got != 0 || st.Exp != 800 {
		t.Fatalf("重复做满不应再发：got=%d exp=%d", got, st.Exp)
	}
	if n := st.MissionCount(MissionTrackSeason, 2); n != 100 {
		t.Fatalf("计数应封顶在 100，得到 %d", n)
	}
	// 等级按累计经验换算：800 → 未到 1200 ⇒ 2 级。
	if lv := st.Level(c); lv != 2 {
		t.Fatalf("800 经验应为 2 级，得到 %d", lv)
	}
}

// 普通任务可无限重复（业主 2026-10-29 反馈）：做满一轮进度归零、轮数 +1，
// 每轮立刻再发一次经验，**不吃** `[weekly gainable exp]` 的当天上限。
func TestRecordMissionNormalRepeatableUnlimited(t *testing.T) {
	c := loadFixture(t)
	day := "2026-04-05"
	st := State{Version: stateVersion}
	// `[normal mission] 1 daily_mission 4 300`
	for round := 1; round <= 5; round++ {
		var got uint32
		st, got = st.RecordMission(c, day, MissionTrackNormal, 1, 4)
		if got != 300 {
			t.Fatalf("第 %d 轮应给 300，得到 %d", round, got)
		}
		if n := st.MissionCount(MissionTrackNormal, 1); n != 0 {
			t.Fatalf("做满一轮后进度应归零，得到 %d", n)
		}
		if r := st.Rounds["0:1"]; r != uint32(round) {
			t.Fatalf("轮数 = %d，应为 %d", r, round)
		}
		if want := uint32(round) * 300; st.Exp != want {
			t.Fatalf("累计经验 = %d，应为 %d", st.Exp, want)
		}
	}
	// 轮内推进：只加进度，不发经验。
	st, got := st.RecordMission(c, day, MissionTrackNormal, 1, 2)
	if got != 0 || st.MissionCount(MissionTrackNormal, 1) != 2 || st.Exp != 1500 {
		t.Fatalf("轮内推进：got=%d n=%d exp=%d", got, st.MissionCount(MissionTrackNormal, 1), st.Exp)
	}
	// 一次事件跨多轮：2 次补齐本轮 + 7 次 = 再满两轮，进度留在 2。
	st, got = st.RecordMission(c, day, MissionTrackNormal, 1, 7)
	if got != 600 || st.Rounds["0:1"] != 7 || st.MissionCount(MissionTrackNormal, 1) != 1 {
		t.Fatalf("跨轮：got=%d rounds=%d n=%d", got, st.Rounds["0:1"], st.MissionCount(MissionTrackNormal, 1))
	}
	// 普通任务经验不写进当天赛季池（那只池子只封顶赛季任务）。
	if st.DailyExp != 0 {
		t.Fatalf("普通任务不应占用赛季任务的当天上限池，daily=%d", st.DailyExp)
	}
	// 行视图：进度 = 轮内次数、次数 = 轮数。
	rows := st.MissionProgressList(c, MissionTrackNormal, len(c.NormalMissions))
	if rows[0].Progress != 1 || rows[0].Times != 7 {
		t.Fatalf("行视图 = %+v", rows[0])
	}
	// 满级封顶：不再无限加经验。
	st.Exp = c.MaxExp() - 100
	st, got = st.RecordMission(c, day, MissionTrackNormal, 1, 4)
	if got != 100 || st.Exp != c.MaxExp() {
		t.Fatalf("满级封顶：got=%d exp=%d max=%d", got, st.Exp, c.MaxExp())
	}
}

// 老存档迁移：旧口径把"已做满"记成 Missions==Count + Rewarded。
// 第一次再推进时应折算成 1 轮，然后正常开第二轮。
func TestRecordMissionNormalMigratesOldCompletedRound(t *testing.T) {
	c := loadFixture(t)
	day := "2026-04-05"
	// `[normal mission] 6 clear_moon_lake 1 300`
	key := missionKey(MissionTrackNormal, 6)
	st := State{
		Version:  stateVersion,
		DailyKey: day,
		Missions: map[string]uint32{key: 1},
		Rewarded: map[string]bool{key: true},
	}
	rows := st.MissionProgressList(c, MissionTrackNormal, len(c.NormalMissions))
	if rows[5].Times != 1 || rows[5].Progress != 0 {
		t.Fatalf("迁移前的行视图 = %+v", rows[5])
	}
	st, got := st.RecordMission(c, day, MissionTrackNormal, 6, 1)
	if got != 300 || st.Rounds[key] != 2 || st.MissionCount(MissionTrackNormal, 6) != 0 {
		t.Fatalf("迁移后：got=%d rounds=%d n=%d", got, st.Rounds[key], st.MissionCount(MissionTrackNormal, 6))
	}
	if st.Rewarded[key] {
		t.Fatal("普通任务的旧 Rewarded 标记应被清掉")
	}
}

// 当天上限 7150（源 `[weekly gainable exp]`；本机按业主口径当作**当天**上限）：
// 超出的部分丢弃，不累积到明天 —— 这条只对**赛季任务**生效。
func TestRecordMissionDailyCap(t *testing.T) {
	c := loadFixture(t)
	if c.WeeklyGainableExp == 0 {
		t.Fatal("夹具应带 weekly gainable exp")
	}
	day := "2026-04-05"
	// DailyKey 必须与本次一致，否则会先被当成换日而清零（正确行为）。
	st := State{Version: stateVersion, DailyKey: day, DailyExp: c.WeeklyGainableExp - 100}
	st, got := st.RecordMission(c, day, MissionTrackSeason, 1 /* proper_dungeon_clear 100 次 800 经验 */, 100)
	if got != 100 {
		t.Fatalf("应只发到当天上限：got=%d", got)
	}
	if st.DailyExp != c.WeeklyGainableExp {
		t.Fatalf("当天经验 = %d，应封顶在 %d", st.DailyExp, c.WeeklyGainableExp)
	}
	st, got = st.RecordMission(c, day, MissionTrackSeason, 12, 5)
	if got != 0 {
		t.Fatalf("当天上限已满不应再发，得到 %d", got)
	}
}

// 换日：计数与经验池整组清零，新的一天重新开始（业主口径：**每天都能再刷一轮**）。
func TestRecordMissionDailyRollover(t *testing.T) {
	c := loadFixture(t)
	st := State{Version: stateVersion}
	st, _ = st.RecordMission(c, "2026-04-05", MissionTrackSeason, 2, 100)
	if st.DailyExp == 0 {
		t.Fatal("第一天应拿到经验")
	}
	// 换日后再做满同一条：应当**再给一次**（这正是每日口径要的效果）。
	st, got := st.RecordMission(c, "2026-04-06", MissionTrackSeason, 2, 100)
	if got != 800 {
		t.Fatalf("换日后做满应再给 800，得到 %d", got)
	}
	if st.DailyKey != "2026-04-06" || st.DailyExp != 800 || st.MissionCount(MissionTrackSeason, 2) != 100 {
		t.Fatalf("换日状态不对：day=%s daily=%d count=%d",
			st.DailyKey, st.DailyExp, st.MissionCount(MissionTrackSeason, 2))
	}
}

// RollDaily 的首次迁移：老存档没有 DailyKey（空串）时**只补键、不清进度**，
// 否则升级那一刻会把玩家当天的进度误清。换日才清。
func TestRollDailyFirstMigrationKeepsProgress(t *testing.T) {
	st := State{Version: stateVersion, Missions: map[string]uint32{"2:1": 1}, DailyExp: 300}
	next := st.RollDaily("2026-04-05")
	if next.DailyKey != "2026-04-05" {
		t.Fatalf("应补上 DailyKey，得到 %q", next.DailyKey)
	}
	if next.Missions["2:1"] != 1 || next.DailyExp != 300 {
		t.Fatalf("首次迁移不该清进度：missions=%v daily=%d", next.Missions, next.DailyExp)
	}
	// 同一天重复调用：保持不变。
	if again := next.RollDaily("2026-04-05"); again.DailyExp != 300 || again.Missions["2:1"] != 1 {
		t.Fatalf("同一天不该清：%+v", again)
	}
	// 真正换日：任务计数、已发标记与经验池都清，已领奖励（Claimed）**不清**。
	withClaim := next
	withClaim.Claimed = map[string]bool{"0:1": true}
	rolled := withClaim.RollDaily("2026-04-06")
	if rolled.Missions != nil || rolled.Rewarded != nil || rolled.DailyExp != 0 {
		t.Fatalf("换日应清任务与经验池：%+v", rolled)
	}
	if !rolled.Claimed["0:1"] {
		t.Fatal("已领奖励不该被换日清掉（那是赛季一次性的）")
	}
}

// 状态读写要保留角色 State 里的其它键。
func TestStateRoundTripPreservesUnknownKeys(t *testing.T) {
	raw := []byte(`{"level":115,"bag":{"gold":7}}`)
	next, err := WriteState(raw, State{Version: stateVersion, Exp: 900})
	if err != nil {
		t.Fatalf("WriteState: %v", err)
	}
	back, err := ReadState(next)
	if err != nil || back.Exp != 900 {
		t.Fatalf("ReadState: exp=%d err=%v", back.Exp, err)
	}
	if !contains(string(next), `"level":115`) || !contains(string(next), `"gold":7`) {
		t.Fatalf("其它键被丢了：%s", next)
	}
}

func contains(s, sub string) bool {
	for i := 0; i+len(sub) <= len(s); i++ {
		if s[i:i+len(sub)] == sub {
			return true
		}
	}
	return false
}

// 里程买经验：25 里程 = 100 经验（客户端 39482/39483 + 买经验窗口的夹取钉死）。
// 上限取「请求 / 满级余量 / 里程余额」三者最小，扣费只按**实际到账**的 100 点单位算。
func TestBuyExpClampsToMileageAndMaxExp(t *testing.T) {
	c := loadFixture(t)

	// 余额只够 40 个单位：100 请求 → 实际 40、扣 1000 里程、加 4000 经验。
	st, bought, cost, err := State{Version: stateVersion}.BuyExp(c, 100, 1000)
	if err != nil || bought != 40 || cost != 1000 || st.Exp != 4000 {
		t.Fatalf("buy 100@1000: bought=%d cost=%d exp=%d err=%v", bought, cost, st.Exp, err)
	}

	// 请求小于余额：按请求买。
	st, bought, cost, err = State{Version: stateVersion}.BuyExp(c, 2, 100)
	if err != nil || bought != 2 || cost != 50 || st.Exp != 200 {
		t.Fatalf("buy 2@100: bought=%d cost=%d exp=%d err=%v", bought, cost, st.Exp, err)
	}

	// 余额不足一个单位以上的零头：只买得起 1 个。
	st, bought, cost, err = State{Version: stateVersion}.BuyExp(c, 2, 30)
	if err != nil || bought != 1 || cost != 25 || st.Exp != 100 {
		t.Fatalf("buy 2@30: bought=%d cost=%d exp=%d err=%v", bought, cost, st.Exp, err)
	}

	// 满级前最后一个 100 点单位可以买；只剩零头（50）时没有可买单位。
	st, bought, cost, err = State{Version: stateVersion, Exp: 49900}.BuyExp(c, 5, 1000)
	if err != nil || bought != 1 || cost != 25 || st.Exp != 50000 {
		t.Fatalf("buy 5@49900: bought=%d cost=%d exp=%d err=%v", bought, cost, st.Exp, err)
	}
	if _, _, _, err = (State{Version: stateVersion, Exp: 49950}).BuyExp(c, 1, 1000); err == nil {
		t.Fatal("只剩 50 点余量时买不到一个 100 点单位，必须报错")
	}

	// 里程为 0：拒绝且状态不变。
	if st, _, _, err = (State{Version: stateVersion}).BuyExp(c, 1, 0); err == nil || st.Exp != 0 {
		t.Fatalf("余额 0 必须拒绝：exp=%d err=%v", st.Exp, err)
	}
}
