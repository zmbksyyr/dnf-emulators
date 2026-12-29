package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/pvf"
	"strings"
	"testing"
)

func gateNum(v int32) pvf.Token   { return pvf.Token{Type: 0, Value: v} }
func gateText(s string) pvf.Token { return pvf.Token{Type: 3, Text: s} }

func gateSession(t *testing.T) (*Session, *characters.Store, string) {
	t.Helper()
	const source = "quest-gate-source"
	ctx := context.Background()
	// Single-connection in-memory DB: no host-volume journal files are involved.
	path := ":memory:"
	store, err := characters.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { store.Close() })
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "GateRole", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	g := catalog.Gameplay{
		Source:               pvf.ArchiveSnapshot{Checksum: source},
		ExperienceThresholds: []uint64{100, 1000},
		Rules: map[string]catalog.Script{
			"n_quest/questparameter.etc": {Cells: []pvf.Token{
				gateText("[basic level penalty]"), gateNum(10000),
				gateText("[green level penalty]"), gateNum(1), gateNum(10), gateNum(10000),
				gateText("[grey level penalty]"), gateNum(11), gateNum(100), gateNum(5000),
				gateText("[exp reward table]"), gateNum(0), gateNum(0), gateNum(0), gateNum(-1),
				gateText("[gold reward table]"), gateNum(10), gateNum(20),
			}},
		},
		Items: map[uint32]catalog.Item{},
	}
	q := catalog.QuestCatalog{
		Source: pvf.ArchiveSnapshot{Checksum: source},
		Quests: map[uint32]catalog.QuestDefinition{
			30001: {
				ID:           30001,
				MinimumLevel: 1,
				MaximumLevel: 100,
				Kind:         "[no conditions]",
				ExposedByNPC: 1,
			},
		},
	}
	starter := &catalog.Starter{
		Source:      pvf.ArchiveSnapshot{Checksum: source},
		Professions: []catalog.Profession{{ID: 0, Job: "[fighter]"}},
	}
	s := &Session{Store: store, Gameplay: &g, Catalog: &q, Starter: starter, Role: role}
	return s, store, source
}

func gatePacket(q uint16) []byte {
	return []byte{31, 0, byte(q), byte(q >> 8)}
}

func TestQuestAcceptRequiresLevel2AndCompletedTutorial(t *testing.T) {
	ctx := context.Background()
	s, store, source := gateSession(t)
	// Character was just created: level 1, tutorial row missing.
	if _, err := s.Handle(31, gatePacket(30001)); err == nil || !strings.Contains(err.Error(), "level") {
		t.Fatalf("level 1 accept = %v, want level refusal", err)
	}
	// Level 2 but tutorial still incomplete.
	role := s.Role
	if _, _, err := store.AddExperience(ctx, role.ID, "gate-level", 100, s.Gameplay.Level); err != nil {
		t.Fatal(err)
	}
	role.Level = s.Gameplay.Level(100)
	s.Role = role
	if _, err := s.Handle(31, gatePacket(30001)); err == nil || !strings.Contains(err.Error(), "tutorial") {
		t.Fatalf("tutorial-pending accept = %v, want tutorial refusal", err)
	}
	// Mark tutorial complete for this source (same row FinishTutorial writes).
	if err := store.MarkTutorialComplete(ctx, role.ID, source); err != nil {
		t.Fatal(err)
	}
	packets, err := s.Handle(31, gatePacket(30001))
	if err != nil {
		t.Fatalf("gated accept: %v", err)
	}
	if len(packets) == 0 || packets[0].Name != "quest_accepted" || packets[0].ID != 31 {
		t.Fatalf("accept packets = %+v", packets)
	}
}

func TestQuestAcceptCapsActiveQuestsAt30ButReacceptSameQuestPasses(t *testing.T) {
	ctx := context.Background()
	s, store, source := gateSession(t)
	role := s.Role
	if _, _, err := store.AddExperience(ctx, role.ID, "gate-level", 100, s.Gameplay.Level); err != nil {
		t.Fatal(err)
	}
	role.Level = 2
	s.Role = role
	if err := store.MarkTutorialComplete(ctx, role.ID, source); err != nil {
		t.Fatal(err)
	}
	// 30 active quests already occupy the old server's character_quest rows.
	for i := 0; i < 30; i++ {
		if err := store.AcceptQuest(ctx, role.ID, uint16(40000+i), source, 1); err != nil {
			t.Fatal(err)
		}
	}
	if _, err := s.Handle(31, gatePacket(30001)); err == nil || !strings.Contains(err.Error(), "slots") {
		t.Fatalf("31st quest accept = %v, want slot refusal", err)
	}
	// Reinserting one of the existing quests is exempt from the 30-row cap
	// (SQL 191102: count<30 OR EXISTS same quest). Handle returns the retry
	// packet for an already accepted quest.
	if err := store.AcceptQuest(ctx, role.ID, 30001, source, 1); err != nil {
		t.Fatal(err)
	}
	packets, err := s.Handle(31, gatePacket(30001))
	if err != nil {
		t.Fatalf("same-quest accept: %v", err)
	}
	if len(packets) == 0 || packets[0].Name != "quest_accept_retry" {
		t.Fatalf("same-quest packets = %+v", packets)
	}
}
