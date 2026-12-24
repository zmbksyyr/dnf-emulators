package protocol

import (
	"bytes"
	"testing"
)

func TestRealPartyNativeSeatsIncludeCaptainZero(t *testing.T) {
	got, err := PartyDirectConnectionSeats115([8]byte{2, 0, 2, 2})
	want := []byte{0, 2, 1, 0, 0, 2, 1, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0}
	if err != nil || !bytes.Equal(got, want) {
		t.Fatalf("member row placement: %x %v", got, err)
	}
	slot := byte(0)
	mapBody, err := StartMap(StartMapState{ReuseRoom: true, Map: 1, PartyActorSlot: &slot})
	if err != nil || mapBody[len(mapBody)-1] != 0 {
		t.Fatalf("captain seat0 map: %x %v", mapBody, err)
	}
	for _, body := range [][]byte{{0, 77, 0, 1, 0, 0, 0, 0}, {0, 192, 0, 1, 0, 2, 0, 0, 0, 0, 0, 0, 0}, {0, 195, 0, 1, 1}} {
		got, err := RealPartyRoomSync115(body, 1)
		if err != nil || !bytes.Equal(got, body) {
			t.Fatalf("member identity rewritten: %x %v", got, err)
		}
		if _, err := RealPartyRoomSync115(body, 0); err == nil {
			t.Fatal("foreign inner seat accepted")
		}
		for n := 0; n < len(body); n++ {
			if _, err := RealPartyRoomSync115(body[:n], 1); err == nil {
				t.Fatalf("truncated sync accepted: %d", n)
			}
		}
	}
	if _, err := RealPartyRoomSync115([]byte{0, 59, 0, 1}, 1); err == nil {
		t.Fatal("unverified opcode forwarded")
	}
}
