package quest

import (
	"context"
	"dfolauncher/gm/internal/servercompat/character"
	"dfolauncher/gm/internal/servercompat/savecontract"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"fmt"
	"sort"
)

func (s *Service) GraduateOdyssey(ctx context.Context, role storage.Character) (storage.Character, bool, error) {
	if s.Progression == nil || s.Progression.Odyssey == nil || !character.OdysseyRole(role) {
		return role, false, nil
	}
	var state character.State
	if err := json.Unmarshal(role.State, &state); err != nil {
		return role, false, err
	}
	if state.Level < 115 {
		return role, false, nil
	}
	source := s.Progression.Odyssey
	return s.Store.GraduateOdyssey(ctx, role.AccountID, role.ID, role.ConfigVersion, func(current storage.Character) (json.RawMessage, []uint32, error) {
		var state character.State
		if err := json.Unmarshal(current.State, &state); err != nil {
			return nil, nil, err
		}
		if state.Level < 115 || !character.OdysseyRole(current) || current.ConfigVersion != savecontract.Identity() || current.ConfigVersion != s.Catalog.Source.SaveIdentity() {
			return nil, nil, fmt.Errorf("奥德赛毕业条件或来源不符")
		}
		job := s.Professions.Professions[current.Profession].Job
		if job == "" {
			return nil, nil, fmt.Errorf("毕业职业配置缺失")
		}
		// 只采用原版自动完成列表；保留排除项、引导任务及115级后续任务。
		excluded := map[uint32]bool{}
		for _, tag := range []string{"[remove clear quest]", "[show quest]"} {
			inside := false
			for _, token := range source.Definition.Cells {
				if token.Text == tag {
					inside = true
					continue
				}
				if inside && token.Type == 3 {
					break
				}
				if inside && token.Type == 0 && token.Value > 0 {
					excluded[uint32(token.Value)] = true
				}
			}
		}
		inClear, inLevel, first := false, false, false
		seen := map[uint32]bool{}
		for _, token := range source.Definition.Cells {
			switch token.Text {
			case "[quest clear]":
				inClear = true
			case "[/quest clear]":
				inClear = false
			case "[level]":
				if inClear {
					inLevel, first = true, true
				}
			case "[/level]":
				inLevel = false
			}
			if !inClear || !inLevel || token.Type != 0 {
				continue
			}
			if first {
				first = false
				continue
			}
			id := uint32(token.Value)
			q, ok := s.Catalog.Quests[id]
			if !ok || excluded[id] || q.MinimumLevel >= 115 {
				continue
			}
			allowed := false
			for _, j := range q.Jobs {
				allowed = allowed || j == "[all]" || j == job
			}
			for _, g := range cells(q.Script.Cells, "[grow type]") {
				if g.Type != 0 || g.Value >= 0 && g.Value != int32(state.Advancement) {
					allowed = false
				}
			}
			if allowed {
				seen[id] = true
			}
		}
		var ids []uint32
		for id := range seen {
			ids = append(ids, id)
		}
		sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
		var fields map[string]json.RawMessage
		if err := json.Unmarshal(current.State, &fields); err != nil {
			return nil, nil, err
		}
		fields["odyssey_graduated"] = json.RawMessage(`true`)
		fields["creation_mode"] = json.RawMessage(`0`)
		if len(state.CreationOptions) == 12 {
			state.CreationOptions[10] = 0
			fields["creation_options"], _ = json.Marshal(state.CreationOptions)
		}
		raw, err := json.Marshal(fields)
		return raw, ids, err
	})
}
