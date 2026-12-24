package wiretext

import (
	"bytes"
	"testing"
)

func TestLegacyBoundaryIsGBK(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "")
	if NameLimit(29) != 29 {
		t.Fatalf("关闭翻转时沿用各字段原有字节上限")
	}
	encoded, err := Encode("测试")
	if err != nil {
		t.Fatalf("GBK 编码失败：%v", err)
	}
	if want := []byte{0xB2, 0xE2, 0xCA, 0xD4}; !bytes.Equal(encoded, want) {
		t.Fatalf("GBK 线路字节 = % X，期望 % X", encoded, want)
	}
	decoded, err := Decode(encoded)
	if err != nil || decoded != "测试" {
		t.Fatalf("GBK 解码 = %q err=%v", decoded, err)
	}
	// 无法原样回编码的字节序列一律拒绝，避免把码页错配静默写进存档。
	if _, err := Decode([]byte{0xFF, 0xFE}); err == nil {
		t.Fatalf("非 GBK 字节序列必须被拒绝")
	}
	if _, err := Encode(""); err == nil {
		t.Fatalf("空文本必须报错，由调用方决定写空块还是拒绝整包")
	}
}

func TestPinnedBoundaryIsUTF8(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "1")
	if NameLimit(29) != MaxNameBytes {
		t.Fatalf("UTF-8 线路统一使用 %d 字节名字预算，得到 %d", MaxNameBytes, NameLimit(29))
	}
	encoded, err := Encode("测试")
	if err != nil {
		t.Fatalf("UTF-8 编码失败：%v", err)
	}
	if !bytes.Equal(encoded, []byte("测试")) {
		t.Fatalf("UTF-8 线路字节 = % X", encoded)
	}
	decoded, err := Decode(encoded)
	if err != nil || decoded != "测试" {
		t.Fatalf("UTF-8 解码 = %q err=%v", decoded, err)
	}
	if _, err := Decode([]byte{0xB2, 0xE2, 0xCA, 0xD4}); err == nil {
		t.Fatalf("GBK 字节必须被拒绝，否则线路码页没钉住会被静默写进存档")
	}
	if _, err := Decode([]byte{'?'}); err != nil {
		t.Fatalf("问号本身是合法 UTF-8；塌名拦截在 parseName，不在本层")
	}
}
