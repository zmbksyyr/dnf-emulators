package protocol

import (
	"bytes"
	"testing"
)

// 413 的正文按客户端 reader（u8 + u32 + u32）收口在 9 字节，字段序与抓包一致。
func TestMileageDataLayout(t *testing.T) {
	got := MileageData(11, 17)
	want := []byte{0x01, 0x0B, 0x00, 0x00, 0x00, 0x11, 0x00, 0x00, 0x00}
	if !bytes.Equal(got, want) {
		t.Fatalf("MileageData = % x，期望 % x", got, want)
	}
}

// 524 的正文按客户端 reader（u8 + u32×3）收口在 13 字节：前余额、后余额、累计。
func TestUpdateMileageDataLayout(t *testing.T) {
	got := UpdateMileageData(13, 14, 17)
	want := []byte{
		0x02,
		0x0D, 0x00, 0x00, 0x00,
		0x0E, 0x00, 0x00, 0x00,
		0x11, 0x00, 0x00, 0x00,
	}
	if !bytes.Equal(got, want) {
		t.Fatalf("UpdateMileageData = % x，期望 % x", got, want)
	}
}

// 2163 是官服固定向量，16 字节逐字节照抄。
func TestCharacterFatigueMileageIsFixedVector(t *testing.T) {
	got := CharacterFatigueMileage()
	want := []byte{
		0x00, 0x00, 0x00, 0x00, 0xE1, 0x6B, 0xA3, 0x76, 0x3F,
		0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
	}
	if !bytes.Equal(got, want) {
		t.Fatalf("CharacterFatigueMileage = % x，期望 % x", got, want)
	}
}
