package main

import (
	"bytes"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

func TestBirthBootstrapUses565LayoutAndKeepsLegacyUnchangedPackets(t *testing.T) {
	var f struct {
		Starter catalog.Starter
		State   characters.InitialState
		Role    characters.Role
		Hotbar  catalog.Hotbar
	}
	b, e := os.ReadFile("testdata/birth-v21/source.json")
	if e != nil {
		t.Fatal(e)
	}
	if e = json.Unmarshal(b, &f); e != nil {
		t.Fatal(e)
	}
	// The old v21 fixture predated persisted creation-branch projection.
	f.Role.Growth = f.State.Preset
	full, e := prepareEntry(f.Role, f.State, f.Starter, f.Hotbar)
	if e != nil {
		t.Fatal(e)
	}
	full = withInventory(full, nil, f.Role.Level, 0, vaultContents{Capacity: 8})
	core, late, e := splitBirthEntry(full, f.Role, f.State, f.Starter, f.Hotbar)
	if e != nil {
		t.Fatal(e)
	}
	if len(core) != 9 || len(late) != 0 {
		t.Fatalf("bootstrap=%d late=%d", len(core), len(late))
	}
outerPackets:
	for _, p := range core {
		if p.Name == "personal_vault_initialized" {
			if !bytes.Equal(p.Body, []byte{2, 8, 0, 0, 0}) {
				t.Fatal("missing native vault capacity")
			}
			continue
		}
		// The 55.9 v21 capture is historical evidence for the unchanged packets
		// only. selection / actor_basic / actor_detail moved to the 56.5 readers;
		// comparing those three with old fixtures is exactly the regression this
		// test now guards against.
		switch p.Name {
		case "namespace_identity":
			// prepareEntry is the legacy fixture wrapper: channel type stays 0 here.
			want, e := gamewire.NamespaceInitialization565(1, 10, 0)
			if e != nil {
				t.Fatal(e)
			}
			if p.Kind != 0 || p.ID != 2435 || !bytes.Equal(p.Body, want) {
				t.Fatalf("namespace565 identity changed: kind=%d id=%d body=%x", p.Kind, p.ID, p.Body)
			}
			continue
		case "selection":
			if len(p.Body) != 241 || p.Body[0] != 1 || binary.LittleEndian.Uint16(p.Body[9:]) != uint16(f.Role.ID) {
				t.Fatalf("selection565 boundary/identity: len=%d", len(p.Body))
			}
			continue
		case "actor_basic":
			if !gamewire.IsEntry565ActorBasic(p.Body) || binary.LittleEndian.Uint16(p.Body[183:]) != uint16(f.Role.ID) {
				t.Fatalf("actor_basic565 boundary/identity: len=%d", len(p.Body))
			}
			continue
		case "actor_detail":
			if !gamewire.IsEntry565ActorDetail(p.Body) || binary.LittleEndian.Uint16(p.Body[257:]) != uint16(f.Role.ID) {
				t.Fatalf("actor_detail565 boundary/identity: len=%d", len(p.Body))
			}
			continue
		case "initial_skills":
			// The old v21 fixture contains only the base eight skills. New 565
			// characters keep the persisted growth grants in their first NOTI19;
			// the bootstrap split must preserve the prepared packet unchanged.
			for _, prepared := range full {
				if prepared.Name == "initial_skills" {
					if !bytes.Equal(p.Body, prepared.Body) || len(p.Body) <= 128 {
						t.Fatalf("initial565 skills were truncated by bootstrap split: len=%d want=%d", len(p.Body), len(prepared.Body))
					}
					continue outerPackets
				}
			}
			t.Fatal("prepared initial_skills packet absent")
		}
		expected, e := os.ReadFile(filepath.Join("testdata/birth-v21", p.Name+".bin"))
		if e != nil {
			t.Fatal(e)
		}
		if !bytes.Equal(expected, p.Body) {
			t.Fatalf("unchanged legacy packet %s changed (%d/%d)", p.Name, len(expected), len(p.Body))
		}
	}
	if len(f.State.Skills) != 11 {
		t.Fatal("persisted branch skills were reset")
	}
}
