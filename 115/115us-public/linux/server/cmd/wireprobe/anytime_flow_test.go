package main

import (
	"context"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/gamedata"
	"dfolan/internal/workflow"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"github.com/stretchr/testify/require"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestAnytimeNativeSource35DaysTransactionalRewards(t *testing.T) {
	archive := os.Getenv("US115_ANYTIME_PVF")
	if archive == "" {
		t.Skip("set US115_ANYTIME_PVF to candidate inner archive")
	}
	c, e := gamedata.PrepareCatalogs(gamedata.CatalogInputs{Selection: "items,attendance-anytime", ArchivePath: archive, DerivedCacheDir: "-"}, gamedata.CatalogAdapters{})
	require.NoError(t, e)
	require.NotNil(t, c.AttendanceAnytime)
	ctx := context.Background()
	store, e := database.Open(ctx, database.Config{SQLitePath: filepath.Join(t.TempDir(), "anytime.sqlite3")})
	require.NoError(t, e)
	defer store.Close()
	require.NoError(t, store.MigrateAdventure(ctx))
	account, e := store.DevelopmentAccount(ctx, "anytime")
	require.NoError(t, e)
	role, e := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "Anytime", Request: []byte{}, ConfigVersion: c.Items.Source.SaveIdentity(), State: json.RawMessage(`{"level":115}`)}, 100)
	require.NoError(t, e)
	svc, e := workflow.NewRoutineService(store, *c.AttendanceAnytime, *c.Items)
	require.NoError(t, e)
	require.NoError(t, svc.BindSequentialClears(time.UTC, 9))
	w := &worldSession{anytime: svc, account: account, role: role}
	require.Len(t, svc.Rules.Daily, 35)
	require.Len(t, svc.Rules.Cumulative, 4)
	start, e := time.ParseInLocation("2006-01-02 15:04:05", svc.Rules.Dates.Start, time.UTC)
	require.NoError(t, e)
	for d := 0; d < len(svc.Rules.Daily); d++ {
		now := start.AddDate(0, 0, d).Add(time.Minute)
		_, e = w.anytimeStatus(ctx, now, "day", uint32(d+1))
		require.Error(t, e)
		for n := uint32(0); n < svc.Rules.ProperDungeonCount; n++ {
			run := fmt.Sprintf("anytime-%d-%d", d, n)
			receipt := character.ClearReceipt{Source: role.ConfigVersion, Run: run, RecommendedDungeonClear: true, DungeonID: 1001, CharacterLevel: 115, CompletedAt: now.Add(time.Duration(n+1) * time.Second)}
			commit := func() (bool, error) {
				_, applied, e := store.CommitCharacterEvent(ctx, account, role.ID, role.ConfigVersion, "clear:"+run, "anytime-test", func(current database.Character) (json.RawMessage, json.RawMessage, error) {
					raw, e := json.Marshal(receipt)
					return current.State, raw, e
				})
				return applied, e
			}
			applied, e := commit()
			require.NoError(t, e)
			require.True(t, applied)
			applied, e = commit()
			require.NoError(t, e)
			require.False(t, applied)
		}
		now = now.Add(time.Minute)
		p, e := w.anytimeStatus(ctx, now, "", 0)
		require.NoError(t, e)
		body := anytimeBody(svc.Rules, p)
		require.Len(t, body, 37)
		require.EqualValues(t, 2370, binary.LittleEndian.Uint32(body))
		require.EqualValues(t, 1, binary.LittleEndian.Uint32(body[29:]))
		require.EqualValues(t, d, binary.LittleEndian.Uint32(body[25:]))
		p, e = w.anytimeStatus(ctx, now, "day", uint32(d+1))
		require.NoError(t, e)
		_, e = w.anytimeStatus(ctx, now, "day", uint32(d+1))
		require.NoError(t, e)
		for _, row := range svc.Rules.Cumulative {
			if uint32(d+1) >= row.Required {
				_, e = w.anytimeStatus(ctx, now, "cumulative", row.Index)
				require.NoError(t, e)
			}
		}
	}
	mails, e := store.Mailbox(ctx, account, role.ID)
	require.NoError(t, e)
	require.Len(t, mails, 39)
	t.Logf("source=%s days=35 cumulative=4 mails=39 duplicate_clear_and_claim_safe", svc.Rules.SourceChecksum)
}
