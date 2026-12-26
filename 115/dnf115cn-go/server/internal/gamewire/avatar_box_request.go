package gamewire

import (
	"encoding/binary"
	"fmt"
)

type AvatarBoxRequest struct {
	Slot                  uint16
	Category, Subcategory byte
	Templates             []uint32
	Options               []uint16
}

// Exact55 capturedCMD160 request58: slot16/count32/category8/sub8,
// category templates32*N,optionCount8,(template32,option8)*N,two zero bytes,
// zero cipher padding. N is determined by the server's PVF category.
func DecodeAvatarBox(p []byte, templates []uint32) (AvatarBoxRequest, error) {
	var r AvatarBoxRequest
	n := len(templates)
	need := 8 + 4*n + 1 + 5*n + 2
	if n < 1 || n > 32 || len(p) < need || len(p) > need+7 || binary.LittleEndian.Uint32(p[2:6]) != 1 {
		return r, fmt.Errorf("invalid avatar box envelope")
	}
	r.Slot = binary.LittleEndian.Uint16(p)
	r.Category = p[6]
	r.Subcategory = p[7]
	for i, id := range templates {
		if binary.LittleEndian.Uint32(p[8+4*i:]) != id {
			return r, fmt.Errorf("avatar category does not match source")
		}
	}
	at := 8 + 4*n
	if int(p[at]) != n {
		return r, fmt.Errorf("avatar option count mismatch")
	}
	at++
	for _, id := range templates {
		if binary.LittleEndian.Uint32(p[at:]) != id {
			return r, fmt.Errorf("avatar option item mismatch")
		}
		r.Templates = append(r.Templates, id)
		r.Options = append(r.Options, uint16(p[at+4]))
		at += 5
	}
	for _, v := range p[at:] {
		if v != 0 {
			return r, fmt.Errorf("unknown avatar box tail")
		}
	}
	return r, nil
}
