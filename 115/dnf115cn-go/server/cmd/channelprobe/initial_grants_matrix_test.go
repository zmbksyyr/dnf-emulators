package main

import (
	"bytes"
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
	"path/filepath"
	"testing"
)

// Every playable profession shares the character-file grant rules. Exercise
// the real catalog, a fresh SQLite role, and the actual 56.5 entry builders so
// a class-specific filter or truncation cannot silently return the base eight.
func TestInitialGrantsReachBothEntryPacketsForEveryPlayableProfession(t *testing.T) {
	const source = "df06c8caaec7ebdc749e2ed907aa4db9445193a0a8f227108ee72447d63fc30d"
	root := filepath.Join("..", "..", "..", "..", "..", "末世录服务端源码", "data", "catalog")
	c, err := catalog.LoadStarter(filepath.Join(root, "starter.json"), source)
	if err != nil {
		t.Skipf("canonical starter unavailable: %v", err)
	}
	h, err := catalog.LoadHotbar(filepath.Join("..", "..", "..", "..", "..", "work", "pvf-ref-re", "service-smoke2", "initial-hotbar.json"), source)
	if err != nil {
		t.Skipf("runtime hotbar unavailable: %v", err)
	}
	for _, p := range c.Professions {
		if p.ID > 17 {
			continue
		}
		t.Run(p.Job, func(t *testing.T) {
			options := []byte{0, 0, 0, 0, 255, 0, 1, 0, 0, 0, 0, 0}
			preset, err := p.CreationPreset(options, 1)
			if err != nil {
				t.Skipf("job has no growth-1 creation preset: %v", err)
			}
			want := map[uint16]byte{}
			var order []uint16
			for _, list := range [][]catalog.Skill{p.Skills, preset.Skills} {
				for _, skill := range list {
					if want[skill.ID] == 0 {
						want[skill.ID] = skill.Level
						order = append(order, skill.ID)
					}
				}
			}
			ctx := context.Background()
			store, err := characters.Open(filepath.Join(t.TempDir(), "role.sqlite"), characters.Policy{InitialFatigue: 156})
			if err != nil {
				t.Fatal(err)
			}
			defer store.Close()
			role, err := store.Create(ctx, fmt.Sprintf("GrantJob%02d", p.ID), p.ID, options)
			if err != nil {
				t.Fatal(err)
			}
			state, err := store.EnsureInitial(ctx, role, c)
			if err != nil {
				t.Fatal(err)
			}
			if len(state.Skills) != len(order) {
				t.Fatalf("state skills=%d want=%d", len(state.Skills), len(order))
			}
			plan, err := prepareEntry(role, state, c, h)
			if err != nil {
				t.Fatal(err)
			}
			// New characters are BirthStage=pending and pass through the final
			// bootstrap split before sending. Exercise that real path too: it
			// must not discard the state-backed growth grants.
			full := withInventory(plan, nil, role.Level, 0, vaultContents{Capacity: 8})
			core, late, err := splitBirthEntry(full, role, state, c, h)
			if err != nil {
				t.Fatal(err)
			}
			if len(core) != 9 || len(late) != 0 {
				t.Fatalf("first entry core=%d late=%d want 9/0", len(core), len(late))
			}
			plan = core
			var detail, skills []byte
			for _, packet := range plan {
				if packet.Name == "actor_detail" {
					detail = packet.Body
				}
				if packet.Name == "initial_skills" {
					skills = packet.Body
				}
			}
			if len(detail) != 1029 || detail[359] != 0 || detail[393] != 255 {
				t.Fatalf("actor_detail base layout=%d", len(detail))
			}
			off := 394
			for page := 0; page < 2; page++ {
				count := int(detail[off])
				off++
				if count != len(order) {
					t.Fatalf("actor_detail page %d skills=%d want=%d grants=%v", page, count, len(order), state.PresetSkillIDs)
				}
				for i, id := range order {
					gotID := binary.LittleEndian.Uint16(detail[off:])
					if gotID != id || detail[off+2] != want[id] {
						t.Fatalf("actor_detail page %d row %d id=%d level=%d want id=%d level=%d", page, i, gotID, detail[off+2], id, want[id])
					}
					off += 3
				}
				off += 53
			}
			// NOTI19 uses one length-prefixed protobuf page per tree. Both must
			// contain every granted skill, not just the base list.
			if len(skills) < 4 {
				t.Fatal("initial_skills packet absent")
			}
			// Each skill row embeds field 2 = numeric skill ID. Count the exact
			// builder output for the same trees as an independent size check.
			trees, err := entrySkillTrees(p, state, h, characters.SkillLayout{})
			if err != nil {
				t.Fatal(err)
			}
			wantSkills, err := gamewire.SkillInfo(role.Level, trees, state.RemainingSP)
			if err != nil {
				t.Fatal(err)
			}
			if !bytes.Equal(skills, wantSkills) {
				t.Fatalf("initial_skills differs from granted trees: bytes=%d want=%d", len(skills), len(wantSkills))
			}
		})
	}
}
