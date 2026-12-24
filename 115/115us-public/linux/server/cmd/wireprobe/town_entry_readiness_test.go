package main

import (
	"bytes"
	"encoding/binary"
	"testing"
	"testing/synctest"
	"time"

	"dfolan/internal/game/wire"
	"dfolan/internal/legion"
)

func TestTownEntryQuotaWaitsForScenePosition(t *testing.T) {
	t.Setenv("DFO_ISPINS_MODE", "unlimited")
	synctest.Test(t, func(t *testing.T) {
		c, conn, _ := newDispatchTestClient()
		c.selectedCharacterID = 7
		c.connection = &connectionSession{done: make(chan struct{})}
		defer close(c.connection.done)
		c.ispinsPostSelection(7)
		time.Sleep(2 * time.Second)
		synctest.Wait()
		if conn.Len() != 0 {
			t.Fatal("quota data sent while scene could still be loading")
		}
		for _, r := range []*clientRequest{
			{frame: wire.Frame{Type: 1, ID: 2}, verified: true},
			{frame: wire.Frame{Type: 1, ID: 35}, verified: false},
			{frame: wire.Frame{Type: 0, ID: 35}, verified: true},
		} {
			c.dispatchIspins(r)
			if conn.Len() != 0 || !c.worldState.pendingTownEntryInfo {
				t.Fatal("non-readiness input released pending quota")
			}
		}
		r := &clientRequest{frame: wire.Frame{Type: 1, ID: 35}, verified: true}
		if c.dispatchIspins(r) != dispatchNext {
			t.Fatal("quota restoration swallowed town movement")
		}
		quota, err := legion.IspinsEntryCharacterInfo(true, [4]bool{}, [5]byte{})
		if err != nil {
			t.Fatal(err)
		}
		raw := conn.Bytes()
		for i, id := range []uint16{2254, 781, 782} {
			if len(raw) < 16 || binary.LittleEndian.Uint16(raw[1:3]) != id {
				t.Fatalf("missing quota packet %d", id)
			}
			n := int(binary.LittleEndian.Uint32(raw[3:7]))
			if n < 16 || n > len(raw) {
				t.Fatal("invalid output frame size")
			}
			body, err := wire.DecryptPayload(c.keys, id, raw[16:n])
			want := [][]byte{quota, weeklyDifficultyInfoUserTown, weeklyDifficultyInfoCharacTown}[i]
			if err != nil || !bytes.Equal(body, want) {
				t.Fatalf("native quota payload changed for %d: %v", id, err)
			}
			raw = raw[n:]
		}
		if len(raw) != 0 || c.worldState.pendingTownEntryInfo {
			t.Fatal("unexpected output or quota still pending")
		}
		written := conn.Len()
		c.dispatchIspins(r)
		if conn.Len() != written {
			t.Fatal("subsequent position input duplicated login quota")
		}
	})
}

func TestTownEntryQuotaClearedOnCharacterExit(t *testing.T) {
	w := &worldSession{pendingTownEntryInfo: true}
	clearSelectedWorld(w)
	if w.pendingTownEntryInfo {
		t.Fatal("pending login quota leaked to another character")
	}
}
