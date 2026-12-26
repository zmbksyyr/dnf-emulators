package characters

import (
	"encoding/hex"
	"testing"
)

// 2026-09-16 v70 实测明文(runtime/diagnostic-v70-20260916-011117,
// game-1789539090274818100-request-282-id-2139.bin 解密后):角色 10 在冒险图鉴里
// 对背包第 25 格的装备按下"添加装备"。0x00..0x0C 是发送器没写的栈残留,解析必须
// 忽略;0x1A 之后是密码分组填充,必须为零。
const capturedAdventureRegisterV70 = "0100000000000000010000000000000000010000000019000000000000000000"

func TestDecodeAdventureRegistrationReadsOnlyTheSenderWrittenFields(t *testing.T) {
	raw, err := hex.DecodeString(capturedAdventureRegisterV70)
	if err != nil {
		t.Fatal(err)
	}
	r, err := DecodeAdventureRegistration(raw)
	if err != nil {
		t.Fatal(err)
	}
	if r.Mode != 0 || r.Space != 1 || r.Kind != 0 || r.Slot != 25 {
		t.Fatalf("captured registration decoded as %+v", r)
	}
}

func TestDecodeAdventureRegistrationRejectsForeignEnvelopes(t *testing.T) {
	raw, err := hex.DecodeString(capturedAdventureRegisterV70)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = DecodeAdventureRegistration(raw[:0x19]); err == nil {
		t.Fatal("a body shorter than the 26-byte sender blob must be refused")
	}
	dirty := append([]byte(nil), raw...)
	dirty[len(dirty)-1] = 7
	if _, err = DecodeAdventureRegistration(dirty); err == nil {
		t.Fatal("non-zero cipher padding must be refused")
	}
	mode := append([]byte(nil), raw...)
	mode[0x0D] = 1
	if _, err = DecodeAdventureRegistration(mode); err == nil {
		t.Fatal("an unknown registration mode must be refused")
	}
}
