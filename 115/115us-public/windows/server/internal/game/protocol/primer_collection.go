package protocol

import (
	"encoding/binary"
	"fmt"
)

const (
	PrimerCraftOpcode       uint16 = 2385
	PrimerExchangeOpcode    uint16 = 2386
	PrimerCollectionOpcode  uint16 = 2842
	PrimerCollectionRecords        = 13
)

// Native senders 14057D6B0 / 140525680 append 21 / 29 bytes. The
// first 13 bytes are stack residue. See docs/protocol/primer-collection.md.
type PrimerCraftRequest struct{ Option, Template uint32 }
type PrimerExchangeRequest struct{ Option, Batches, From, To uint32 }

func primerCollectionBody(p []byte, size int) error {
	if len(p) != size && len(p) != (size+7)&^7 {
		return fmt.Errorf("invalid primer request length %d", len(p))
	}
	for _, value := range p[size:] {
		if value != 0 {
			return fmt.Errorf("nonzero primer request padding")
		}
	}
	return nil
}

func DecodePrimerCraft(p []byte) (PrimerCraftRequest, error) {
	if err := primerCollectionBody(p, 21); err != nil {
		return PrimerCraftRequest{}, err
	}
	return PrimerCraftRequest{binary.LittleEndian.Uint32(p[13:17]), binary.LittleEndian.Uint32(p[17:21])}, nil
}

func DecodePrimerExchange(p []byte) (PrimerExchangeRequest, error) {
	if err := primerCollectionBody(p, 29); err != nil {
		return PrimerExchangeRequest{}, err
	}
	return PrimerExchangeRequest{binary.LittleEndian.Uint32(p[13:17]), binary.LittleEndian.Uint32(p[17:21]), binary.LittleEndian.Uint32(p[21:25]), binary.LittleEndian.Uint32(p[25:29])}, nil
}

type PrimerPieceCount struct{ Piece, Count uint32 }

// NOTI2842's native reader 140575920 copies exactly 104 bytes; getter
// 14057B640 compares the first dword with the PVF piece ID, then reads count.
func PrimerCollectionSnapshot(rows []PrimerPieceCount) ([]byte, error) {
	if len(rows) != PrimerCollectionRecords {
		return nil, fmt.Errorf("primer snapshot requires %d source groups", PrimerCollectionRecords)
	}
	out := make([]byte, PrimerCollectionRecords*8)
	seen := map[uint32]bool{}
	for i, row := range rows {
		if row.Piece == 0 || row.Piece > 0x7fffffff || row.Count > 0x7fffffff || seen[row.Piece] {
			return nil, fmt.Errorf("invalid primer snapshot row")
		}
		seen[row.Piece] = true
		binary.LittleEndian.PutUint32(out[i*8:], row.Piece)
		binary.LittleEndian.PutUint32(out[i*8+4:], row.Count)
	}
	return out, nil
}

// Both native ACK handlers consume only the central status/error envelope.
func PrimerCollectionSuccess() []byte { return []byte{1} }
func PrimerCollectionFailure() []byte { return []byte{0, 0, 0} }
