package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestMailSendExact55RowsAndPadding(t *testing.T) {
	b, e := appendMailText(nil, "收件人", 20)
	if e != nil {
		t.Fatal(e)
	}
	b = binary.LittleEndian.AppendUint32(b, 0)
	b = append(b, make([]byte, 11)...)
	b, e = appendMailText(b, "测试正文", 512)
	if e != nil {
		t.Fatal(e)
	}
	b = append(b, make([]byte, 5)...)
	for len(b)%8 != 0 {
		b = append(b, 0)
	}
	r, e := DecodeMailSend(94, b)
	if e != nil || r.Recipient != "收件人" || r.Body != "测试正文" || r.Attachments != 0 {
		t.Fatal(r, e)
	}
	for n := 0; n < 20; n++ {
		if _, e = DecodeMailSend(94, b[:n]); e == nil {
			t.Fatal("truncated mail accepted")
		}
	}
	if _, e = DecodeMailSend(94, append(b, 1)); e == nil {
		t.Fatal("nonzero tail")
	}
}
func TestMailUses64BitIdentityAndCurrentQueryTail(t *testing.T) {
	id := uint64(1) << 40
	body, e := MailTextList([]characters.Mail{{ID: id, SenderID: 9, Sender: "Sender", Body: "Hello", Created: 1700000000, State: 1}})
	if e != nil {
		t.Fatal(e)
	}
	if binary.LittleEndian.Uint64(body[2:10]) != id {
		t.Fatal("mail ID truncated")
	}
	if len(MailOpen(2)) != 4 {
		t.Fatal("open branch missing byte")
	}
	q, e := MailRecipient(characters.Role{Name: "Receiver", Profession: 11, Growth: 5, Level: 16})
	if e != nil || len(q) != 1+4+8+1+2+7+4 {
		t.Fatal(len(q), e)
	}
}
