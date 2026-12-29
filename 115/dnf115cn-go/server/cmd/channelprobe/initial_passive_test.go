package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"testing"
)

func TestSelectedPriestGrowthAndSourceSkillsStayConsistent(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	p, e := c.Profession(14)
	if e != nil {
		t.Fatal(e)
	}
	state := characters.InitialState{Profession: 14, Source: hash, BirthStage: "complete", Attributes: p.Attributes, Skills: append([]catalog.Skill(nil), p.Skills...)}
	for _, sk := range p.Branches[1].Skills {
		if sk.Condition <= 1 {
			state.Skills = append(state.Skills, sk)
			state.PresetSkillIDs = append(state.PresetSkillIDs, sk.ID)
		}
	}
	h, e := catalog.LoadHotbar("../../configs/initial-hotbar.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	role := characters.Role{ID: 1, Name: "PriestTest", Profession: 14, Growth: 1, Level: 1, CreatedAt: "2026-09-12T00:00:00Z"}
	plan, e := prepareEntry(role, state, c, h)
	if e != nil {
		t.Fatal(e)
	}
	// Independently decode the protobuf hierarchy used by NOTI19.
	var walk func([]byte, int) []uint64
	walk = func(b []byte, depth int) (ids []uint64) {
		for len(b) > 0 {
			tag, n := binary.Uvarint(b)
			if n <= 0 {
				t.Fatal("invalid tag")
			}
			b = b[n:]
			switch tag & 7 {
			case 0:
				v, n := binary.Uvarint(b)
				if n <= 0 {
					t.Fatal("invalid scalar")
				}
				b = b[n:]
				if depth == 2 && tag>>3 == 2 {
					ids = append(ids, v)
				}
			case 2:
				ln, n := binary.Uvarint(b)
				if n <= 0 || ln > uint64(len(b)-n) {
					t.Fatal("invalid message")
				}
				b = b[n:]
				if depth == 0 && tag>>3 == 2 || depth == 1 && tag>>3 == 3 {
					ids = append(ids, walk(b[:ln], depth+1)...)
				}
				b = b[ln:]
			default:
				t.Fatal("unexpected protobuf wire type")
			}
		}
		return
	}
	for _, packet := range plan {
		if packet.Name == "actor_basic" {
			// 56.5: verify the new envelope and actorID only. Profession,
			// growth and level live inside the unmapped 178-byte blob.
			if !gamewire.IsEntry565ActorBasic(packet.Body) || binary.LittleEndian.Uint16(packet.Body[183:]) != uint16(role.ID) {
				t.Fatal("actor_basic565 identity mismatch")
			}
		}
		if packet.Name == "initial_skills" {
			ids := walk(packet.Body[4:], 0)
			seen := map[uint64]bool{}
			for _, id := range ids {
				seen[id] = true
			}
			for _, id := range []uint64{1, 7, 13, 16, 19, 169, 190, 197, 511} {
				if !seen[id] {
					t.Fatal("source-granted growth skill lost", id)
				}
			}
			return
		}
	}
	t.Fatal("skill notification missing")
}
