package characters

import (
	"encoding/hex"
	"testing"
)

func mustHex(t *testing.T, s string) []byte {
	t.Helper()
	b, err := hex.DecodeString(s)
	if err != nil {
		t.Fatalf("bad fixture %q: %v", s, err)
	}
	return b
}

// Real captured bodies (runtime/**/game-*-request-*-id-707.bin.decrypted, 330
// samples in 177 sessions) keep working; anything with a second field is
// refused instead of being treated as "item id plus something".
func TestDecodeShopPurchaseCountQuery(t *testing.T) {
	for _, hexBody := range []string{
		"f188d71700000000", // 400001265, 307 of 330 samples
		"0200000000000000",
		"0100000000000000",
		"39e7f50500000000", // 100001593
		"578bd71700000000", // 400000247
	} {
		body := mustHex(t, hexBody)
		q, err := DecodeShopPurchaseCountQuery(body)
		if err != nil {
			t.Fatalf("%s rejected: %v", hexBody, err)
		}
		if q.ItemID == 0 && hexBody != "0000000000000000" {
			t.Fatalf("%s decoded to a zero item id", hexBody)
		}
	}
	if q, err := DecodeShopPurchaseCountQuery(mustHex(t, "f188d71700000000")); err != nil || q.ItemID != 400001265 {
		t.Fatalf("400001265 decode = %+v, %v", q, err)
	}
	for _, bad := range []string{"f188d71701000000", "f188d717", "f188d7170000000000", "f188d717000000ff"} {
		if _, err := DecodeShopPurchaseCountQuery(mustHex(t, bad)); err == nil {
			t.Fatalf("%s accepted", bad)
		}
	}
}

// CMD862 carries a single space byte: 23 of 23 captured requests are
// "ff" + seven zero bytes.
func TestDecodeSyncItemSpace(t *testing.T) {
	s, err := DecodeSyncItemSpace(mustHex(t, "ff00000000000000"))
	if err != nil || s.Space != SyncItemSpaceAll {
		t.Fatalf("captured body = %+v, %v", s, err)
	}
	for _, hexBody := range []string{"0000000000000000", "0300000000000000"} {
		if _, err := DecodeSyncItemSpace(mustHex(t, hexBody)); err != nil {
			t.Fatalf("%s rejected: %v", hexBody, err)
		}
	}
	for _, bad := range []string{"ff00000000000100", "ff000000000000", "ff0000000000000000"} {
		if _, err := DecodeSyncItemSpace(mustHex(t, bad)); err == nil {
			t.Fatalf("%s accepted", bad)
		}
	}
}
