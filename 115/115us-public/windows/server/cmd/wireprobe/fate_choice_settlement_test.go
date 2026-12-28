package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"dfolan/internal/inventory"
	"dfolan/internal/savecontract"
	"encoding/json"
	"path/filepath"
	"testing"

	"github.com/stretchr/testify/require"
)

// TestFateChoiceClearMailsRewardsAndLeaves 钉住业主 2026-10-29 的口径：
// CMD1895 到达 ⇒ 邮件发奖（按 RunID 幂等）＋ 公告 ＋ 走 leaveDungeon 回城，
// 不伪造结算/翻牌帧（本副本 dgn 已把 exp/result board/reward card/gold/clear reward 全关）。
func TestFateChoiceClearMailsRewardsAndLeaves(t *testing.T) {
	ctx := context.Background()
	store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite,
		SQLitePath: filepath.Join(t.TempDir(), "fate-choice.sqlite3")})
	require.NoError(t, err)
	require.NoError(t, store.MigrateMailbox(ctx))
	account, err := store.DevelopmentAccount(ctx, "fate-choice-fixture")
	require.NoError(t, err)
	version := savecontract.Identity()
	role, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "fate-clear",
		ConfigVersion: version, Request: []byte{0}, State: json.RawMessage(`{"level":115}`)}, 100)
	require.NoError(t, err)

	w := &worldSession{account: account, role: role, store: store,
		state: database.WorldState{Position: database.WorldPosition{Town: 214, Area: 0, X: 100, Y: 100}},
		activeDungeon: &dungeon.Session{RunID: "0123456789abcdef0123456789abcdef",
			Definition: catalog.DungeonDefinition{ID: fateChoiceDungeonID}, Loaded: true}}
	var events []map[string]any
	plan, err := w.fateChoiceClear(ctx, func(note map[string]any) { events = append(events, note) })
	require.NoError(t, err)

	// 回城链：leaveDungeon 自己带 CMD42 应答，主循环见到它会清掉副本会话。
	require.NotEmpty(t, plan)
	require.Equal(t, "dungeon_leave_ack", plan[0].Name)
	require.EqualValues(t, 42, plan[0].ID)
	var alarm, notice bool
	for _, p := range plan {
		alarm = alarm || p.Name == "fate_choice_mailbox_alarm" && p.ID == 99
		notice = notice || p.Name == "fate_choice_clear_notice" && p.ID == 488
	}
	require.True(t, alarm, "回城帧列里没有新邮件提示 NOTI99")
	require.True(t, notice, "回城帧列里没有公告 NOTI488")

	mails, err := store.Mailbox(ctx, account, role.ID)
	require.NoError(t, err)
	require.Len(t, mails, 1)
	require.Len(t, mails[0].Assets, len(fateChoiceRewards))
	for i, asset := range mails[0].Assets {
		var item inventory.MailItem
		require.NoError(t, json.Unmarshal(asset.Item, &item))
		require.NotNil(t, item.Stack)
		require.Equal(t, fateChoiceRewards[i].Template, item.Stack.Template)
		require.Equal(t, fateChoiceRewards[i].Amount, item.Stack.Amount)
		require.Equal(t, inventory.GrantExpireTime, item.Stack.ExpireTime)
	}
	require.Len(t, events, 1)
	require.Equal(t, "fate_choice_clear", events[0]["kind"])
	require.Equal(t, true, events[0]["mail_applied"])

	// 同一趟重复上报（客户端没收到回包时会重发）只回城、不重复发奖。
	if _, err = w.fateChoiceClear(ctx, nil); err != nil {
		t.Fatal(err)
	}
	mails, err = store.Mailbox(ctx, account, role.ID)
	require.NoError(t, err)
	require.Len(t, mails, 1)

	// 别的副本不认这一帧：保持静默（nil plan），与它此前被丢弃的行为一致。
	w.activeDungeon = &dungeon.Session{RunID: "feedfacefeedfacefeedfacefeedface",
		Definition: catalog.DungeonDefinition{ID: 100004131}, Loaded: true}
	plan, err = w.fateChoiceClear(ctx, nil)
	require.NoError(t, err)
	require.Nil(t, plan)
}
