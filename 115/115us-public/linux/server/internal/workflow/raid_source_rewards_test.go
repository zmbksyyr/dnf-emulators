package workflow

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
	"dfolan/internal/loot"
	"encoding/json"
	"errors"
	"path/filepath"
	"reflect"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

func sourceRaidFixture(t *testing.T) (*SourceRaidRewardService, *legionRewardStoreFake, *catalog.RaidSourceRules) {
	t.Helper()
	legacy, store, _ := delezieRewardServiceFixture(t)
	r := &catalog.RaidSourceRules{
		Header:       catalog.ScriptRecord{Path: "fixture/raid.etc", SHA256: "header"},
		WeeklyClears: 1, WeeklyRewards: 1,
		Modes:   map[string][]catalog.RaidSourcePhase{},
		Rewards: &catalog.RaidSourceRewards{Source: catalog.ScriptRecord{Path: "reward.etc", SHA256: "reward"}, Modes: map[string]catalog.DelezieModeRewards{}},
	}
	for _, mode := range []string{"normal", "hard", "single", "match"} {
		r.Modes[mode] = []catalog.RaidSourcePhase{{}}
		r.Rewards.Modes[mode] = catalog.DelezieModeRewards{Rewards: []catalog.DelezieRewardRow{
			{Row: 1, Kind: "party_card", Group: -1, Weight: 1, Template: 11},
			{Row: 2, Kind: "squad_item", Group: -1, Weight: 1, Template: 12},
			{Row: 3, Kind: "pcroom_card", Group: -1, Weight: 1, Template: 13},
			{Row: 4, Kind: "bidding_item", Weight: 1, Template: 999},
			{Row: 5, Kind: "bidding_fail_item", Weight: 1, Template: 998},
			{Row: 6, Kind: "trophy_shop", Weight: 1, Template: 997},
		}, Common: []catalog.DelezieCommonRewardRow{{Row: 7, Kind: "squad_item", Weight: 1, Template: 996}}}
	}
	return &SourceRaidRewardService{Store: store, Awarder: legacy.Awarder, Boxes: legacy.Boxes}, store, r
}

func TestSourceRaidRewardAtomicRecoveryAndFrozenLottery(t *testing.T) {
	for _, mode := range []string{"normal", "hard", "single", "match"} {
		t.Run(mode, func(t *testing.T) {
			s, store, rules := sourceRaidFixture(t)
			ctx, now := context.Background(), time.Date(2026, 10, 20, 10, 0, 0, 0, time.UTC)
			calls := 0
			draw := func(uint64) (uint64, error) { calls++; return 0, nil }
			saved, plan, err := s.freezePersonal(ctx, store.role, s.Awarder.Catalog.Source, rules, mode, "run", false, now, draw)
			if err != nil || calls != 2 || len(plan.Products) != 2 || len(plan.Draw.Deferred) != 3 || len(plan.Draw.Common) != 1 {
				t.Fatal(plan, calls, err)
			}
			// First product fits, second fails: the first must not leak into
			// the bag, and the pending parcel and receipt remain retryable.
			bag, _ := inventory.ReadBag(saved.State)
			bag.Items = []inventory.BagItem{{Slot: 69, Template: 13, Amount: 1}}
			store.role.State, _ = inventory.SaveBag(saved.State, bag)
			before := string(store.role.State)
			if _, _, err = s.ClaimPersonal(ctx, saved, rules.Header.Path, "run"); err == nil || string(store.role.State) != before || len(store.receipts) != 1 {
				t.Fatal("partial grant committed", err)
			}
			s.Boxes.(legionWrapperSource)[11] = loot.RewardBox{Pools: []loot.RewardBoxPool{{Candidates: []loot.RewardBoxCandidate{{Template: 21, Count: 99, Weight: 1}}}}}
			_, replay, err := s.freezePersonal(ctx, saved, s.Awarder.Catalog.Source, rules, mode, "run", false, now.Add(7*24*time.Hour), draw)
			if err != nil || calls != 2 || !reflect.DeepEqual(plan, replay) {
				t.Fatal("replay rerolled", calls, err)
			}
			bag.Items = nil
			store.role.State, _ = inventory.SaveBag(store.role.State, bag)
			saved, err = s.RecoverPersonal(ctx, store.role)
			if err != nil {
				t.Fatal(err)
			}
			bag, _ = inventory.ReadBag(saved.State)
			amounts := map[uint32]uint32{}
			for _, item := range bag.Items {
				amounts[item.Template] += item.Amount
			}
			if amounts[21] != 4 || amounts[22] != 3 || len(amounts) != 2 {
				t.Fatal(amounts)
			}
			_, all, _ := readSourceRaidProgress(saved.State)
			p := all[rules.Header.Path]
			if p.Clears != 1 || p.Rewards != 1 || !p.Pending["run"].PersonalClaimed || len(p.Pending["run"].Draw.Deferred) != 3 || len(p.Pending["run"].Draw.Common) != 1 {
				t.Fatal("lost shared obligations", p)
			}
			again, _, err := s.ClaimPersonal(ctx, saved, rules.Header.Path, "run")
			if err != nil || string(again.State) != string(saved.State) || len(store.receipts) != 2 {
				t.Fatal("duplicate claim mutated state", err)
			}
			if !strings.Contains(string(saved.State), `"unrelated":{"keep":true}`) || !strings.Contains(string(saved.State), `"bakal_raid_rewards":{"keep":"other raid"}`) {
				t.Fatal("old save fields lost")
			}
		})
	}
}

func TestSourceRaidRewardLimitsScopesAndReplayConflicts(t *testing.T) {
	s, store, r := sourceRaidFixture(t)
	ctx, now := context.Background(), time.Date(2026, 10, 20, 8, 59, 59, 0, time.UTC)
	saved, _, err := s.FreezePersonal(ctx, store.role, s.Awarder.Catalog.Source, r, "normal", "run", false, now)
	if err != nil {
		t.Fatal(err)
	}
	before := string(saved.State)
	for _, change := range []struct {
		mode string
		pc   bool
	}{{"hard", false}, {"normal", true}} {
		if _, _, err = s.FreezePersonal(ctx, saved, s.Awarder.Catalog.Source, r, change.mode, "run", change.pc, now); err == nil || string(store.role.State) != before {
			t.Fatal("conflicting replay accepted")
		}
	}
	if _, _, err = s.FreezePersonal(ctx, saved, s.Awarder.Catalog.Source, r, "single", "other", false, now); !errors.Is(err, ErrSourceRaidWeeklyLimit) {
		t.Fatal(err)
	}
	if err = SourceRaidAdmission(saved, r, "match", now); !errors.Is(err, ErrSourceRaidWeeklyLimit) {
		t.Fatal(err)
	}
	// A second source header has its own quota, including identical run IDs.
	r2 := *r
	r2.Header.Path = "fixture/other-raid.etc"
	saved, _, err = s.FreezePersonal(ctx, saved, s.Awarder.Catalog.Source, &r2, "normal", "run", false, now)
	if err != nil {
		t.Fatal(err)
	}
	// Cross the established US weekly boundary. Keep old unclaimed parcels.
	saved, _, err = s.FreezePersonal(ctx, saved, s.Awarder.Catalog.Source, r, "match", "next-week", false, now.Add(time.Second))
	_, all, _ := readSourceRaidProgress(saved.State)
	if err != nil || len(all) != 2 || len(all[r.Header.Path].Pending) != 2 || all[r.Header.Path].Clears != 1 {
		t.Fatal(all, err)
	}
	// Source values, not a parallel Go constant, control the quota.
	r.WeeklyClears, r.WeeklyRewards = 2, 2
	if _, _, err = s.FreezePersonal(ctx, saved, s.Awarder.Catalog.Source, r, "hard", "source-raised-cap", false, now.Add(time.Second)); err != nil {
		t.Fatal(err)
	}
	if _, _, err = s.FreezePersonal(ctx, saved, s.Awarder.Catalog.Source, r, "normal", "run", false, now); err == nil {
		t.Fatal("changed rule replay accepted")
	}
}

func TestSourceRaidRewardRejectsIncompleteSourceWithoutConsumingClear(t *testing.T) {
	for _, failure := range []string{"wrapper", "mode", "source", "quota", "random", "ledger"} {
		t.Run(failure, func(t *testing.T) {
			s, store, r := sourceRaidFixture(t)
			source, mode := s.Awarder.Catalog.Source, "normal"
			draw := func(uint64) (uint64, error) { return 0, nil }
			switch failure {
			case "wrapper":
				s.Boxes = nil
			case "mode":
				delete(r.Modes, mode)
			case "source":
				source.Checksum = "foreign"
			case "quota":
				r.WeeklyClears = 0
			case "random":
				draw = func(uint64) (uint64, error) { return 0, errors.New("rng unavailable") }
			case "ledger":
				store.role.State = json.RawMessage(`{"source_raid_rewards":null}`)
			}
			before := string(store.role.State)
			if _, _, err := s.freezePersonal(context.Background(), store.role, source, r, mode, "run", false, time.Now(), draw); err == nil || string(store.role.State) != before || len(store.receipts) != 0 {
				t.Fatal("failed freeze committed", err)
			}
		})
	}
}

func TestSourceRaidRewardSQLiteConcurrentFreezeAndReopen(t *testing.T) {
	s, fake, r := sourceRaidFixture(t)
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "raid.sqlite3")
	store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: path, MaxConnections: 4})
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	account, err := store.DevelopmentAccount(ctx, "raid-owner")
	if err != nil {
		t.Fatal(err)
	}
	role, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "raid-owner", Request: []byte{1}, ConfigVersion: fake.role.ConfigVersion, State: fake.role.State}, 1)
	if err != nil {
		t.Fatal(err)
	}
	s.Store = store
	var calls atomic.Int32
	draw := func(uint64) (uint64, error) { calls.Add(1); return 0, nil }
	now := time.Now()
	var wg sync.WaitGroup
	results := make(chan database.Character, 8)
	failures := make(chan error, 8)
	for i := 0; i < 8; i++ {
		wg.Go(func() {
			saved, _, err := s.freezePersonal(ctx, role, s.Awarder.Catalog.Source, r, "normal", "same-run", false, now, draw)
			results <- saved
			failures <- err
		})
	}
	wg.Wait()
	close(results)
	close(failures)
	for err := range failures {
		if err != nil {
			t.Fatal(err)
		}
	}
	if calls.Load() != 2 {
		t.Fatalf("concurrent clear rerolled %d pools", calls.Load())
	}
	for saved := range results {
		role = saved
	}
	store.Close()
	reopened, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: path})
	if err != nil {
		t.Fatal(err)
	}
	defer reopened.Close()
	s.Store, s.Boxes = reopened, nil
	role, err = s.RecoverPersonal(ctx, role)
	if err != nil {
		t.Fatal(err)
	}
	before := string(role.State)
	role, _, err = s.ClaimPersonal(ctx, role, r.Header.Path, "same-run")
	if err != nil || string(role.State) != before {
		t.Fatal("persistent receipt did not deduplicate", err)
	}
	bag, _ := inventory.ReadBag(role.State)
	if len(bag.Items) != 2 {
		t.Fatal(bag)
	}
}
