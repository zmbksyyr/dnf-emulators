package protocol

import (
	"bytes"
	"dfolan/internal/wiretext"
	"encoding/binary"
	"encoding/hex"
	"testing"
)

// 0x146D780E9 收包侧走 0x146D78070 -> 0x146E90CF0，码页读自全局
// 0x14F0FC530（与其余线路文本同一开关），并非固定 CP65001。本向量钉住
// DFO_WIRE_TEXT_UTF8=1 口径；默认 GBK 口径见下一个用例。
func TestMailboxCurrentNativeUTF8Wire(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "1")
	got, e := MailboxList(nil, []MailTextView{{ID: 209, Sender: "奇迹加速", Text: "奖励已送达，请查收。", SentAt: 1791328792, Status: 2}}, 1)
	if e != nil {
		t.Fatal(e)
	}
	want, e := hex.DecodeString("000001000100d100000000000000000000000c000000e5a587e8bfb9e58aa0e9809f1e000000e5a596e58ab1e5b7b2e98081e8bebeefbc8ce8afb7e69fa5e694b6e380821882c56a02000000000000")
	if e != nil {
		t.Fatal(e)
	}
	if !bytes.Equal(got, want) {
		t.Fatalf("wire=%x want=%x", got, want)
	}
	// Valid UTF-8 outside GBK must also survive unchanged, rather than making
	// the whole stored letter disappear during an unnecessary GBK conversion.
	text := "邮件𠮷"
	got, e = MailboxList(nil, []MailTextView{{ID: 1, Sender: "GM", Text: text, SentAt: 1791328792, Status: 1}}, 1)
	if e != nil || !bytes.Contains(got, []byte(text)) {
		t.Fatalf("UTF8 text lost: %x %v", got, e)
	}
}

// 现网客户端按全局 0x14F0FC530（GBK/CP936）读邮件字符串；默认口径下正文
// 必须是 GBK，再原样发 UTF-8 就是整封乱码。
func TestMailboxListEncodesGBKByDefault(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "0")
	const sender, text = "奇迹加速", "奖励已送达，请查收。"
	got, e := MailboxList(nil, []MailTextView{{ID: 209, Sender: sender, Text: text, SentAt: 1791328792, Status: 2}}, 1)
	if e != nil {
		t.Fatal(e)
	}
	for _, s := range []string{sender, text} {
		gbk, e := wiretext.Encode(s)
		if e != nil {
			t.Fatal(e)
		}
		if !bytes.Contains(got, gbk) {
			t.Fatalf("GBK %q missing: %x", s, got)
		}
		if bytes.Contains(got, []byte(s)) {
			t.Fatalf("raw UTF-8 %q leaked into CP936 wire: %x", s, got)
		}
	}
}

func mailSendPayload(name, text []byte) []byte {
	p := binary.LittleEndian.AppendUint32(nil, uint32(len(name)))
	p = append(p, name...)
	p = append(p, 0, 0, 0, 0)
	p = append(p, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
	p = binary.LittleEndian.AppendUint32(p, uint32(len(text)))
	p = append(p, text...)
	p = append(p, 0, 0, 0, 0, 0)
	return append(p, make([]byte, (16-len(p)%16)%16)...)
}

// 客户端发信同样按全局码页写字，收包侧必须按同一口径解回。
func TestDecodeMailSendUsesWireCodepage(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "0")
	name, e := wiretext.Encode("奇迹加速")
	if e != nil {
		t.Fatal(e)
	}
	text, e := wiretext.Encode("附件在邮件里。")
	if e != nil {
		t.Fatal(e)
	}
	req, e := DecodeMailSend(94, mailSendPayload(name, text))
	if e != nil {
		t.Fatal(e)
	}
	if req.Recipient != "奇迹加速" || req.Text != "附件在邮件里。" {
		t.Fatalf("decoded recipient=%q text=%q", req.Recipient, req.Text)
	}
}

func TestMailboxAttachmentAndLetterUseSameSentAt(t *testing.T) {
	const sentAt = uint32(1791328792)
	got, e := MailboxList([]MailAttachmentView{{ID: 208, MessageID: 209, Sender: "奇迹加速", Gold: 100, SentAt: sentAt}}, []MailTextView{{ID: 209, Sender: "奇迹加速", Text: "奖励已送达，请查收。", SentAt: sentAt, Status: 1}}, 1)
	if e != nil {
		t.Fatal(e)
	}
	off := 2 + 8
	nameLen := int(binary.LittleEndian.Uint32(got[off:]))
	off += 4 + nameLen
	// Gold/template/reserved/count/durability/quality/reserved fields, then the
	// native 181-byte item record. This layout is from NOTI97's native reader.
	off += 4 + 4 + 1 + 4 + 2 + 1 + 4 + 2 + 2 + CurrentItemRecordSize
	if n := binary.LittleEndian.Uint32(got[off:]); n != sentAt {
		t.Fatalf("attachment timestamp=%d", n)
	}
	off += 4 + 8 + 1 + 2 + 2 + 8 + 4
	nameLen = int(binary.LittleEndian.Uint32(got[off:]))
	off += 4 + nameLen
	textLen := int(binary.LittleEndian.Uint32(got[off:]))
	off += 4 + textLen
	if n := binary.LittleEndian.Uint32(got[off:]); n != sentAt {
		t.Fatalf("letter timestamp=%d", n)
	}
	for _, text := range []string{"a\x00b", string([]byte{255})} {
		if _, e := MailboxList(nil, []MailTextView{{ID: 1, Sender: "GM", Text: text, Status: 1}}, 1); e == nil {
			t.Fatal("invalid text accepted")
		}
	}
}
