package protocol

import (
	"encoding/binary"
	"testing"
)

func TestPrimerCollectionNativeLayouts(t *testing.T) {
	// Synthetic vectors from the native sender's byte stores, not live captures.
	craft := make([]byte, 24)
	for i := 0; i < 13; i++ {
		craft[i] = 0xa5
	}
	binary.LittleEndian.PutUint32(craft[13:], 2)
	binary.LittleEndian.PutUint32(craft[17:], 100401598)
	r, err := DecodePrimerCraft(craft)
	if err != nil || r.Option != 2 || r.Template != 100401598 {
		t.Fatalf("craft: %+v %v", r, err)
	}
	craft[23] = 1
	if _, err := DecodePrimerCraft(craft); err == nil {
		t.Fatal("nonzero padding accepted")
	}
	exchange := make([]byte, 32)
	for i, v := range []uint32{1, 3, 10415214, 10415215} {
		binary.LittleEndian.PutUint32(exchange[13+i*4:], v)
	}
	x, err := DecodePrimerExchange(exchange)
	if err != nil || x.Option != 1 || x.Batches != 3 || x.From != 10415214 || x.To != 10415215 {
		t.Fatalf("exchange: %+v %v", x, err)
	}
	for _, size := range []int{0, 13, 28, 30, 33} {
		if _, err := DecodePrimerExchange(make([]byte, size)); err == nil {
			t.Fatalf("accepted size %d", size)
		}
	}
	rows := make([]PrimerPieceCount, PrimerCollectionRecords)
	for i := range rows {
		rows[i] = PrimerPieceCount{Piece: uint32(10415214 + i), Count: uint32(i * 7)}
	}
	body, err := PrimerCollectionSnapshot(rows)
	if err != nil || len(body) != 104 || binary.LittleEndian.Uint32(body[0:]) != 10415214 || binary.LittleEndian.Uint32(body[100:]) != 84 {
		t.Fatalf("snapshot %x %v", body, err)
	}
	rows[1].Piece = rows[0].Piece
	if _, err := PrimerCollectionSnapshot(rows); err == nil {
		t.Fatal("duplicate piece accepted")
	}
}
