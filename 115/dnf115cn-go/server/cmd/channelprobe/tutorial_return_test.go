package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/pvf"
	"dnflocal/internal/tutorial"
	"path/filepath"
	"testing"
)

func TestFirstTutorialReturnPersistsCompletionForScriptedAndCombatEndings(t *testing.T) {
	const source = "tutorial-return-source"
	route := catalog.Tutorial{Job: "[gunner]", Dungeon: 7110, Town: 38, Area: 0, X: 1677, Y: 222}
	for _, combatMarker := range []bool{false, true} {
		name := "scripted"
		if combatMarker {
			name = "combat"
		}
		t.Run(name, func(t *testing.T) {
			ctx := context.Background()
			store, err := characters.Open(filepath.Join(t.TempDir(), "role.sqlite"), characters.Policy{InitialFatigue: 156})
			if err != nil {
				t.Fatal(err)
			}
			defer store.Close()
			if err := store.OpenGameplay(ctx); err != nil {
				t.Fatal(err)
			}
			if err := store.OpenWorld(ctx); err != nil {
				t.Fatal(err)
			}
			role, err := store.Create(ctx, "TutorialReturn", 2, make([]byte, 12))
			if err != nil {
				t.Fatal(err)
			}
			starter := catalog.Starter{
				Source: pvf.ArchiveSnapshot{Checksum: source},
				Professions: []catalog.Profession{{
					ID: 2, Skills: []catalog.Skill{{ID: 3, Level: 1, Condition: 1}},
					Attributes: map[string]float32{"[hp max]": 100, "[mp max]": 100},
				}},
			}
			before, err := store.EnsureInitial(ctx, role, starter)
			if err != nil || before.BirthStage != "pending" {
				t.Fatalf("initial stage=%q err=%v", before.BirthStage, err)
			}
			if err := store.SaveTutorialRoom(ctx, role.ID, source, 53118); err != nil {
				t.Fatal(err)
			}
			if err := store.SavePosition(ctx, role.ID, source, characters.Position{Town: route.Town, Area: route.Area, X: route.X, Y: route.Y}); err != nil {
				t.Fatal(err)
			}
			session := &tutorial.Session{Actor: uint16(role.ID), Role: role.ID, Route: route, Active: true, Completed: combatMarker}
			position, err := finishTutorialReturn(ctx, store, source, session)
			if err != nil {
				t.Fatal(err)
			}
			if position.Town != route.Town || position.X != route.X || session.Active || !session.Graduated {
				t.Fatalf("completion session/position mismatch: pos=%+v active=%v graduated=%v", position, session.Active, session.Graduated)
			}
			after, err := store.EnsureInitial(ctx, role, starter)
			if err != nil || after.BirthStage != "complete" {
				t.Fatalf("completion not persisted: stage=%q err=%v", after.BirthStage, err)
			}
			if room, err := store.TutorialRoom(ctx, role.ID, source); err != nil || room != 0 {
				t.Fatalf("completed tutorial still has resumable room=%d err=%v", room, err)
			}
			saved, err := store.LoadPosition(ctx, role.ID, source, characters.Position{})
			if err != nil || saved.Town != route.Town || saved.X != route.X || saved.Y != route.Y {
				t.Fatalf("town landing not persisted: pos=%+v err=%v", saved, err)
			}
			// Re-login uses the same persisted completion for selection flags
			// and the graduated guard, regardless of profession or ending kind.
			selected, err := characters.SelectSuccess565Completed(role, after.BirthStage == "complete")
			if err != nil || len(selected) != 319 || selected[227] != 78 {
				t.Fatalf("completed selection len=%d err=%v", len(selected), err)
			}
			reopened := &tutorial.Session{Graduated: after.BirthStage == "complete", Role: role.ID}
			if _, err := reopened.Handle(15, make([]byte, 8)); err == nil {
				t.Fatal("graduated role still accepted first-tutorial gate")
			}
		})
	}
}

func TestStoryDungeonReturnDoesNotUseFirstTutorialCompletionCommit(t *testing.T) {
	session := &tutorial.Session{Role: 9, Active: true, Normal: true, Completed: true}
	if _, err := finishTutorialReturn(context.Background(), &characters.Store{}, "source", session); err == nil {
		t.Fatal("normal story dungeon was treated as first tutorial")
	}
	if !session.Active {
		t.Fatal("rejected normal dungeon return mutated session")
	}
}
