package characters

import (
	"encoding/hex"
	"testing"
)

// 2026-09-16 v75 实测明文(runtime/diagnostic-v75-20260916-051449,
// game-1789553702872941300-request-294-id-22.bin 解密后,24 字节):
// 角色 9 在副本里把主背包第 10 格的装备卖掉一件。
// param=1000 npc=1000 n=1 空间0 格号10 数量1 校验23=(10+1+0)*2+1,尾部 4 字节填充。
const capturedSellRequestV75 = "e8030000e803000001000a000100000017000000"

func TestDecodeSellRequestReadsTheCapturedSingleRow(t *testing.T) {
	raw, err := hex.DecodeString(capturedSellRequestV75 + "00000000")
	if err != nil {
		t.Fatal(err)
	}
	r, err := DecodeSellRequest(raw)
	if err != nil {
		t.Fatal(err)
	}
	if r.Param != 1000 || r.NPC != 1000 || len(r.Entries) != 1 {
		t.Fatalf("captured sell request decoded as %+v", r)
	}
	if r.Entries[0].Space != 0 || r.Entries[0].Slot != 10 || r.Entries[0].Count != 1 {
		t.Fatalf("captured sell row decoded as %+v", r.Entries[0])
	}
}

func TestDecodeSellRequestRejectsForeignEnvelopes(t *testing.T) {
	raw, err := hex.DecodeString(capturedSellRequestV75 + "00000000")
	if err != nil {
		t.Fatal(err)
	}
	dirty := append([]byte(nil), raw...)
	dirty[len(dirty)-1] = 3
	if _, err = DecodeSellRequest(dirty); err == nil {
		t.Fatal("non-zero cipher padding must be refused")
	}
	bad := append([]byte(nil), raw...)
	bad[len(bad)-5] = 9
	if _, err = DecodeSellRequest(bad); err == nil {
		t.Fatal("a row whose client checksum does not match must be refused")
	}
	empty := append([]byte(nil), raw...)
	empty[8] = 0
	if _, err = DecodeSellRequest(empty); err == nil {
		t.Fatal("an empty batch must be refused")
	}
	if _, err = DecodeSellRequest(raw[:12]); err == nil {
		t.Fatal("a truncated batch must be refused")
	}
}

// 多选出售(0x146ba43d0)会一次写多条,每条各带一次校验。
func TestDecodeSellRequestReadsABatch(t *testing.T) {
	body := []byte{0xe8, 3, 0, 0, 0xe8, 3, 0, 0, 2,
		0, 10, 0, 1, 0, 0, 0, 23, 0, 0, 0,
		0, 70, 0, 3, 0, 0, 0, 146, 0, 0, 0}
	r, err := DecodeSellRequest(body)
	if err != nil {
		t.Fatal(err)
	}
	if len(r.Entries) != 2 || r.Entries[1].Slot != 70 || r.Entries[1].Count != 3 {
		t.Fatalf("batch decoded as %+v", r.Entries)
	}
	repeat := append([]byte(nil), body...)
	repeat[21] = 10
	repeat[27] = 26
	if _, err = DecodeSellRequest(repeat); err == nil {
		t.Fatal("a batch that repeats one slot must be refused")
	}
}
