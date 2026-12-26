package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

// The zero-record answer is the only content this server can justify today, and
// the client's reader consumes exactly six u32 counters before its commit call.
func TestShopPurchaseCountsEmptyIsSixCounters(t *testing.T) {
	body := ShopPurchaseCounts(nil)
	if len(body) != 25 {
		t.Fatalf("empty answer must be the dispatch flag plus six u32 counters, got %d bytes", len(body))
	}
	if body[0] != 1 {
		t.Fatalf("dispatch success flag = %d, want 1", body[0])
	}
	if !bytes.Equal(body[1:], make([]byte, 24)) {
		t.Fatalf("empty answer must be all zero after the flag, got %x", body)
	}
}

// Section order is fixed by the client reader (classifier 0, 1, 3), and each
// section is "u32 count" then its rows; the second section of a kind carries
// only item + count.
func TestShopPurchaseCountsSectionOrder(t *testing.T) {
	body := ShopPurchaseCounts([]ShopPurchaseGroup{
		{Kind: 3, Slotted: []ShopPurchaseRecord{{ItemID: 7, SlotValue: 8, Count: 9}}, Plain: []ShopPurchasePlainRecord{{ItemID: 10, Count: 11}}},
		{Kind: 0, Slotted: []ShopPurchaseRecord{{ItemID: 1, SlotValue: 2, Count: 3}}},
		{Kind: 1, Plain: []ShopPurchasePlainRecord{{ItemID: 4, Count: 5}}},
		{Kind: 2, Slotted: []ShopPurchaseRecord{{ItemID: 0xdead, Count: 0xbeef}}},
	})
	if body[0] != 1 {
		t.Fatalf("dispatch success flag = %d, want 1", body[0])
	}
	body = body[1:]
	want := []uint32{
		1, 1, 2, 3, // kind 0
		0,       // kind 0 plain (empty section = the counter alone)
		0,       // kind 1 slotted
		1, 4, 5, // kind 1 plain
		1, 7, 8, 9, // kind 3
		1, 10, 11, // kind 3 plain
	}
	if len(body) != len(want)*4 {
		t.Fatalf("unexpected length %d", len(body))
	}
	for i, v := range want {
		if got := binary.LittleEndian.Uint32(body[i*4:]); got != v {
			t.Fatalf("word %d = %d, want %d (body %x)", i, got, v, body)
		}
	}
}
