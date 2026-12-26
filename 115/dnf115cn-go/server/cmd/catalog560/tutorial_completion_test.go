package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/tutorial"
	"encoding/binary"
	"testing"
)

// Exercise the generated 560 catalog, not the old build's patched fixture.
func Test560ImperialScriptCompletion(t *testing.T) {
	d, err := catalog.LoadDungeons("../../../data/client-560/catalog-v104/tutorial-dungeons.json", "741560e93bd46fa8627dcec107cd64e6523502eb22dafed9b77bd1980aacd9fa")
	if err != nil {
		t.Fatal(err)
	}
	dg, err := d.Find(100005277)
	if err != nil {
		t.Fatal(err)
	}
	for _, room := range dg.Rooms {
		if room.ID != 100017906 {
			continue
		}
		if len(room.ScriptClearRows) != 2 || room.ScriptClearSource == "" {
			t.Fatal("560 catalog omitted final cinematic destruction conditions")
		}
		s := tutorial.Session{Actor: 1, Room: room, Dungeon: dg, Active: true, Loaded: true}
		clears := 0
		s.OnClear = func(id uint32) error { clears++; return nil }
		for i, row := range room.ScriptClearRows {
			body := make([]byte, 88)
			binary.LittleEndian.PutUint32(body, 4096+row)
			binary.LittleEndian.PutUint16(body[4:], 65535)
			packets, err := s.Handle(39, body)
			if err != nil {
				t.Fatal(err)
			}
			last := i == len(room.ScriptClearRows)-1
			if s.Completed != last {
				t.Fatalf("completed=%v after row %d", s.Completed, row)
			}
			end := 0
			for _, p := range packets {
				if p.ID == 31 {
					end++
				}
				if p.ID == 115 {
					t.Fatal("fabricated combat boss ack")
				}
			}
			if last && end != 1 || !last && end != 0 {
				t.Fatalf("completion notifications=%d", end)
			}
			replay, err := s.Handle(39, body)
			if err != nil || len(replay) != 1 || replay[0].ID != 39 {
				t.Fatalf("non-idempotent replay: %v %v", replay, err)
			}
		}
		if clears != 1 {
			t.Fatalf("clear callback=%d", clears)
		}
		return
	}
	t.Fatal("final room missing")
}
