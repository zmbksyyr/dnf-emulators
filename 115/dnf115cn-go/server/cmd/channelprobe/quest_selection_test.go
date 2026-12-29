package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/tutorial"
	"encoding/binary"
	"encoding/hex"
	"testing"
)

func TestCapturedStoryRequestMatchesPVFQuestAndStartsMaze(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	d, e := catalog.LoadDungeons("../../../data/catalog/quest-dungeons.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	request, _ := hex.DecodeString("030000000000000000ffff0000000000490c0000000000000000000000000000")
	chosen, e := chooseStoryMaze(d, request, map[uint16]bool{3145: true}, 1)
	if e != nil {
		t.Fatal(e)
	}
	if chosen.QuestID != 3145 || chosen.MazeIndex != 1 {
		t.Fatal("wrong source quest maze", chosen.ID, chosen.QuestID, chosen.MazeIndex)
	}
	// This test isolates selection packet structure; fatigue ownership has its
	// own persistent room-charge regression.
	chosen.NoFatigue = true
	session, e := tutorial.NewQuestDungeon(chosen, 9)
	if e != nil {
		t.Fatal(e)
	}
	packets, e := session.Handle(16, request)
	if e != nil {
		t.Fatal("captured story selection still blocked", e)
	}
	if !session.Active || len(packets) != 3 || packets[0].ID != 16 || packets[1].ID != 28 || packets[2].ID != 29 {
		t.Fatal("story map initialization incomplete")
	}
	if binary.LittleEndian.Uint32(packets[2].Body[32:]) != session.Room.ID || packets[1].Body[7] != chosen.MazeIndex {
		t.Fatal("client map/maze mismatches source")
	}
	if _, e = session.Handle(16, request); e == nil {
		t.Fatal("duplicate active selection accepted")
	}
	if _, e = chooseStoryMaze(d, request, map[uint16]bool{}, 1); e == nil {
		t.Fatal("unaccepted quest admitted")
	}
	copyReq := append([]byte(nil), request...)
	copyReq[16]++
	if _, e = chooseStoryMaze(d, copyReq, map[uint16]bool{3145: true}, 1); e == nil {
		t.Fatal("wrong quest admitted")
	}
	if _, e = chooseStoryMaze(d, request[:4], map[uint16]bool{3145: true}, 1); e == nil {
		t.Fatal("short request admitted")
	}
}
