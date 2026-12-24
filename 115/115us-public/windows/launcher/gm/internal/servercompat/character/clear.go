package character

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/dungeon"
	"dfolauncher/gm/internal/servercompat/progression"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"math"
	"time"
)

type ClearReceipt struct {
	progression.ClearGain
	Source, Run       string
	Elapsed           uint32
	BestElapsed       uint32
	NewRecord         bool
	AllClear          bool
	MonsterExperience uint32
}

func (s *ProgressionService) Clear(ctx context.Context, role storage.Character, run *dungeon.Session, rank byte, now time.Time) (storage.Character, ClearReceipt, bool, error) {
	var receipt ClearReceipt
	fail := func(e error) (storage.Character, ClearReceipt, bool, error) { return role, receipt, false, e }
	if run == nil || !run.Completed() || run.StartedAt.IsZero() || now.Before(run.StartedAt) {
		return fail(fmt.Errorf("clear reward requires completed owned run"))
	}
	b, e := hex.DecodeString(run.RunID)
	if e != nil || len(b) != 16 {
		return fail(fmt.Errorf("invalid clear run identity"))
	}
	key := "clear:" + run.RunID
	var monsterTotal uint64
	// 三处分叉：outcome->>'gain' 在 SQLite 里必须写 json_extract(outcome,'$.gain')；
	// ::bigint 转型要写 CAST(... AS INTEGER)（SQLite 认 INTEGER 亲和性，宽度由 Go 侧的
	// uint64 承接）；SUM/COALESCE 的返回类型也要显式 CAST，否则 NULL/整数会被当成无类型值。
	// 表达式照抄服务端 progression.sql 的 RunMonsterExperience。
	e = s.Store.DB.QueryRow(ctx, dbx.PGOnly("统计副本怪物经验").Lite(`SELECT CAST(COALESCE(SUM(CAST(json_extract(e.outcome,'$.gain') AS INTEGER)),0) AS INTEGER) FROM character_events e JOIN characters c ON c.id=e.character_id WHERE c.account_id=?1 AND c.id=?2 AND e.event_key LIKE ?3`), role.AccountID, role.ID, "monster:"+run.RunID+":%").Scan(&monsterTotal)
	if e != nil {
		return fail(e)
	}
	if monsterTotal > math.MaxUint32 {
		return fail(fmt.Errorf("result monster experience out of range"))
	}
	saved, applied, e := s.Store.CommitCharacterEvent(ctx, role.AccountID, role.ID, s.Catalog.Source.SaveIdentity(), key, s.Rules.Model, func(current storage.Character) (json.RawMessage, json.RawMessage, error) {
		gain, e := progression.DungeonClear(s.Catalog, run.Definition, 0, rank)
		if e != nil {
			return nil, nil, e
		}
		if s.Store != nil {
			if hasGrowth, _ := s.Store.HasActivePremium(ctx, role.AccountID, storage.PremiumGrowth, now); hasGrowth {
				gain.Base = gain.Base + gain.Base*20/100
				gain.Score = gain.Score + gain.Score*20/100
			}
		}
		next, _, e := s.ApplyGain(current, uint64(gain.Base)+uint64(gain.Score))
		if e != nil {
			return nil, nil, e
		}
		elapsed := now.Sub(run.StartedAt).Milliseconds()
		if elapsed > math.MaxUint32 {
			return nil, nil, fmt.Errorf("clear duration out of range")
		}
		state, best, improved, e := saveClearRecord(next.State, run.Definition.ID, uint32(elapsed))
		if e != nil {
			return nil, nil, e
		}
		next.State = state
		all := true
		for _, room := range run.Maze.Rooms {
			monsters, visited := run.Visited[room.Map]
			if !visited {
				all = false
			}
			for _, m := range monsters {
				if !m.NonCombat && !run.Dead[m.Entity] {
					all = false
				}
			}
		}
		outcome, e := json.Marshal(ClearReceipt{ClearGain: gain, Source: s.Catalog.Source.SaveIdentity(), Run: run.RunID, Elapsed: uint32(elapsed), BestElapsed: best, NewRecord: improved, AllClear: all, MonsterExperience: uint32(monsterTotal)})
		return next.State, outcome, e
	})
	if e != nil {
		return fail(e)
	}
	raw, e := s.Store.CharacterEventReceipt(ctx, role.AccountID, role.ID, key)
	if e != nil {
		return fail(e)
	}
	if e = json.Unmarshal(raw, &receipt); e != nil {
		return fail(e)
	}
	if receipt.Source != s.Catalog.Source.SaveIdentity() || receipt.Run != run.RunID || receipt.Rank != rank {
		return fail(fmt.Errorf("clear retry conflicts with saved result"))
	}
	return saved, receipt, applied, nil
}

// The supported dungeon flow currently admits Normal solo difficulty only.
// Keep the record in the same character transaction as the clear reward.
func saveClearRecord(raw json.RawMessage, dungeonID, elapsed uint32) (json.RawMessage, uint32, bool, error) {
	if elapsed == 0 || dungeonID == 0 {
		return nil, 0, false, fmt.Errorf("invalid clear record")
	}
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(raw, &fields); err != nil {
		return nil, 0, false, err
	}
	records := map[string]uint32{}
	if b := fields["dungeon_best_times"]; len(b) > 0 {
		if err := json.Unmarshal(b, &records); err != nil {
			return nil, 0, false, err
		}
	}
	if records == nil {
		records = map[string]uint32{}
	}
	key := fmt.Sprintf("%d:normal:solo", dungeonID)
	best := records[key]
	improved := best == 0 || elapsed < best
	if improved {
		best = elapsed
		records[key] = best
	}
	fields["dungeon_best_times"], _ = json.Marshal(records)
	out, err := json.Marshal(fields)
	return out, best, improved, err
}
