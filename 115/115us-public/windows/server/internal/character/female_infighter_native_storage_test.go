package character_test

import (
	"bytes"
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	. "dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"os"
	"reflect"
	"testing"
)

// This opt-in integration check reads the actual installed candidate archive.
// Only a private SQLite fixture is written; it neither starts the game nor
// treats successful persistence as evidence of client skill execution.
func TestFemaleInfighterNativeCreationLearningAndVPPersistence(t *testing.T) {
	archive := os.Getenv("DFO_TEST_FEMALE_INFIGHTER_ARCHIVE")
	if archive == "" {
		t.Skip("set DFO_TEST_FEMALE_INFIGHTER_ARCHIVE to the installed inner PVF")
	}
	a, err := pvf.LoadArchive(pvf.Options{Path: archive, MaxBytes: 2 << 30})
	if err != nil {
		t.Fatal(err)
	}
	defer a.Close()
	if want := os.Getenv("DFO_TEST_FEMALE_INFIGHTER_SHA256"); want == "" || a.Snapshot().Checksum != want {
		t.Fatalf("candidate identity mismatch: got %s, expected %s", a.Snapshot().Checksum, want)
	}
	c, err := catalog.ImportCharacters(a)
	if err != nil {
		t.Fatal(err)
	}
	l, err := ImportLearningCatalog(a, c)
	if err != nil {
		t.Fatal(err)
	}
	var prof catalog.Profession
	found := false
	for _, p := range c.Professions {
		if p.Path == "character/priest/atpriest.chr" {
			prof, found = p, true
		}
	}
	if !found || len(prof.GrowthAt(5)) == 0 || len(prof.AdvancementGrowth[5]) == 0 {
		t.Fatal("female priest fifth advancement absent from source")
	}
	ctx := context.Background()
	fixture, err := database.OpenTestFixture(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer fixture.Close()
	store := fixture.Storage()
	for _, migrate := range []func(context.Context) error{store.Migrate, store.MigrateCharacterEvents, store.MigratePremiums, store.MigrateQuests, store.MigrateUnifiedOptions} {
		if err := migrate(ctx); err != nil {
			t.Fatal(err)
		}
	}
	account, err := store.DevelopmentAccount(ctx, "female-infighter-native")
	if err != nil {
		t.Fatal(err)
	}
	s := Service{Store: store, Catalog: c, Learning: l, Rules: Rules{InitialLevel: 115, MaxCharacters: 24}}
	name := "FemaleInfighter"
	request := binary.LittleEndian.AppendUint32([]byte{prof.ID}, uint32(len(name)))
	request = append(request, name...)
	request = append(request, 0, 0, 0, 0, 0, 0, 255, 0, 5, 0, 0, 0)
	role, err := s.Create(ctx, account, request)
	if err != nil {
		t.Fatal("create", err)
	}
	var state State
	read := func() {
		t.Helper()
		if err := json.Unmarshal(role.State, &state); err != nil {
			t.Fatal(err)
		}
	}
	read()
	if state.Advancement != 5 || state.Awakening != 0 || state.SourcePath != prof.Path {
		t.Fatal("creation lost fifth advancement", state.Advancement, state.Awakening, state.SourcePath)
	}
	again, err := s.Create(ctx, account, request)
	if err != nil || again.ID != role.ID || !bytes.Equal(again.State, role.State) {
		t.Fatal("creation replay", err)
	}
	if _, err := s.EntrySkills(role); err != nil {
		t.Fatal("initial skill projection", err)
	}
	// Fixture-only SP and an unknown future field test transaction preservation.
	role, _, err = store.CommitCharacterEvent(ctx, account, role.ID, role.ConfigVersion, "fixture-sp", "test-only", func(current Character) (json.RawMessage, json.RawMessage, error) {
		var fields map[string]json.RawMessage
		if err := json.Unmarshal(current.State, &fields); err != nil {
			return nil, nil, err
		}
		fields["skill_points"] = json.RawMessage(`[30000,30000]`)
		fields["future_field"] = json.RawMessage(`{"preserved":true}`)
		raw, err := json.Marshal(fields)
		return raw, json.RawMessage(`{}`), err
	})
	if err != nil {
		t.Fatal(err)
	}
	for stage := byte(1); stage <= 3; stage++ {
		role, _, err = store.CommitCharacterEvent(ctx, account, role.ID, role.ConfigVersion, fmt.Sprintf("awake-%d", stage), "test-awakening", func(current Character) (json.RawMessage, json.RawMessage, error) {
			raw, err := s.ApplyAwakening(current, stage)
			return raw, json.RawMessage(`{}`), err
		})
		if err != nil {
			t.Fatalf("awakening %d: %v", stage, err)
		}
	}
	read()
	if state.Awakening != 3 || state.TechniquePoints != [2]uint16{5, 5} {
		t.Fatal("third awakening did not grant both VP pages")
	}
	for tree := byte(0); tree < 2; tree++ {
		known := map[uint16]byte{}
		grantTriples := func(cells []int32) {
			for i := 0; i+2 < len(cells); i += 3 {
				if cells[i+2] <= 115 && cells[i] > 0 && cells[i+1] > 0 {
					known[uint16(cells[i])] = byte(cells[i+1])
				}
			}
		}
		grantTriples(prof.InitialSkills)
		grantTriples(prof.AdvancementSkills[5])
		for stage := byte(1); stage <= 3; stage++ {
			grants := prof.AwakeningSkills[5][stage]
			for i := 0; i+1 < len(grants); i += 2 {
				known[uint16(grants[i])] = byte(grants[i+1])
			}
		}
		var buy func(uint16, byte, map[uint16]bool)
		buy = func(id uint16, rank byte, visiting map[uint16]bool) {
			t.Helper()
			if known[id] >= rank {
				return
			}
			if visiting[id] {
				t.Fatalf("cyclic source prerequisite at skill %d", id)
			}
			visiting[id] = true
			defer delete(visiting, id)
			d, ok, err := l.Definition(prof.ID, id)
			if err != nil || !ok {
				t.Fatalf("source skill %d missing: %v", id, err)
			}
			pre := d.Ints("[pre required skill]")
			if len(pre)%2 != 0 {
				t.Fatalf("invalid prerequisites for %d", id)
			}
			for i := 0; i < len(pre); i += 2 {
				buy(uint16(pre[i]), byte(pre[i+1]), visiting)
			}
			req := protocol.SkillPurchase{Tree: tree, Entries: []protocol.SkillPurchaseEntry{{ID: id, Delta: rank - known[id]}}}
			var applied bool
			role, applied, err = s.Learn(ctx, role, fmt.Sprintf("learn-%d-%d-%d", tree, id, rank), req)
			if err != nil || !applied {
				t.Fatalf("tree %d skill %d rank %d: applied=%t error=%v", tree, id, rank, applied, err)
			}
			known[id] = rank
		}
		// 317..319 are source-declared interim awakening skills: their caps
		// belong to stage two and disappear at stage three. Do not manufacture
		// ranks for them to make an integration check pass.
		for id := uint16(285); id <= 320; id++ {
			if id >= 317 && id <= 319 {
				d, ok, err := l.Definition(prof.ID, id)
				if err != nil || !ok || !d.ForAwakening(5, 2) || d.ForAwakening(5, 3) {
					t.Fatalf("interim skill %d stage ownership changed: %v", id, err)
				}
				if _, _, err := s.Learn(ctx, role, fmt.Sprintf("interim-%d-%d", tree, id), protocol.SkillPurchase{Tree: tree, Entries: []protocol.SkillPurchaseEntry{{ID: id, Delta: 1}}}); err == nil {
					t.Fatalf("interim skill %d accepted after third awakening", id)
				}
				continue
			}
			buy(id, 1, map[uint16]bool{})
		}
		vp := protocol.SkillPurchase{Tree: tree, Intensions: make([]protocol.SkillVariation, 3), Options: make([]protocol.SkillVariation, 5)}
		ni, no := 0, 0
		for id := uint16(285); id <= 320; id++ {
			d, _, err := l.Definition(prof.ID, id)
			if err != nil {
				t.Fatal(err)
			}
			for _, token := range d.Fields["[variation point]"] {
				if token.Type == 3 && token.Text == "[intension1]" && ni < len(vp.Intensions) {
					vp.Intensions[ni] = protocol.SkillVariation{ID: id, Choice: 1, Status: 1}
					ni++
				}
				if token.Type == 3 && token.Text == "[option2]" && no < len(vp.Options) {
					vp.Options[no] = protocol.SkillVariation{ID: id, Choice: 2, Status: 1}
					no++
				}
			}
		}
		if ni != 3 || no != 5 {
			t.Fatalf("source VP missing: enhancements=%d evolutions=%d", ni, no)
		}
		key := fmt.Sprintf("vp-%d", tree)
		role, _, err = s.Learn(ctx, role, key, vp)
		if err != nil {
			t.Fatal("save VP", tree, err)
		}
		response, err := s.LearningResponse(role, vp)
		if err != nil || len(response) == 0 {
			t.Fatal("VP response", err)
		}
		before := append([]byte(nil), role.State...)
		role, applied, err := s.Learn(ctx, role, key, vp)
		if err != nil || applied || !bytes.Equal(before, role.State) {
			t.Fatal("VP replay changed state", err)
		}
		bad := vp
		bad.Options = append([]protocol.SkillVariation(nil), vp.Options...)
		bad.Options[0].ID = 65535
		if _, _, err := s.Learn(ctx, role, fmt.Sprintf("bad-vp-%d", tree), bad); err == nil {
			t.Fatal("unknown VP skill accepted")
		}
		t.Logf("tree=%d 33 third-awakened skills available, 3 interim skills correctly rejected; saved 3 enhancements and 5 evolutions; replay and invalid-save checks passed", tree)
	}
	if _, err := s.EntrySkills(role); err != nil {
		t.Fatal("learned skill projection", err)
	}
	if restore, err := s.VariationRestore(role); err != nil || len(restore) == 0 {
		t.Fatal("restore VP", err)
	}
	reopened, err := fixture.Reopen(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer reopened.Close()
	roles, err := reopened.Characters(ctx, account)
	if err != nil || len(roles) != 1 {
		t.Fatal("reopen roster", len(roles), err)
	}
	var want, got map[string]any
	if err := json.Unmarshal(role.State, &want); err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal(roles[0].State, &got); err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(want, got) || got["future_field"] == nil {
		t.Fatal("independent SQLite connection lost saved state or unknown fields")
	}
	t.Logf("archive=%s profession=%d advancement=5; creation, awakening, learning, VP and independent SQLite reload passed", c.Source.Checksum, prof.ID)
}
