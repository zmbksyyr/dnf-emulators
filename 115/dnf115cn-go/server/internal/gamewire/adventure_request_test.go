package gamewire

import (
	"encoding/hex"
	"testing"
)

func TestDecodeAdventureInfoRequest565Run33(t *testing.T) {
	raw, _ := hex.DecodeString("03000000000000000000000000000000")
	req, err := DecodeAdventureInfoRequest(raw)
	if err != nil {
		t.Fatal(err)
	}
	if req.Version != "565" || req.RoleID != 3 || req.Mode != 0 {
		t.Fatal("unexpected 565 decode", req)
	}
}

func TestDecodeAdventureInfoRequestLegacy55(t *testing.T) {
	raw := []byte{2, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	req, err := DecodeAdventureInfoRequest(raw)
	if err != nil {
		t.Fatal(err)
	}
	if req.Version != "legacy55" || req.RoleID != 2 || req.Mode != 2 {
		t.Fatal("unexpected legacy decode", req)
	}
}

func TestDecodeAdventureInfoRequestRejectsMalformed(t *testing.T) {
	for _, raw := range [][]byte{
		make([]byte, 15),
		make([]byte, 16),
		{3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1},
	} {
		if _, err := DecodeAdventureInfoRequest(raw); err == nil {
			t.Fatalf("malformed request accepted: %x", raw)
		}
	}
}
