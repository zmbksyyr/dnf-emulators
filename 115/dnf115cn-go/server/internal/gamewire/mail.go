package gamewire

import (
	"bytes"
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
	"golang.org/x/text/encoding/simplifiedchinese"
	"strings"
)

type MailSend struct {
	Recipient, Body string
	Gold            uint32
	Attachments     int
	Items           []characters.MailAttachment
	Special         uint32
	Global          byte
}
type mailCursor struct {
	b   []byte
	off int
}

func (c *mailCursor) take(n int) ([]byte, error) {
	if n < 0 || n > len(c.b)-c.off {
		return nil, fmt.Errorf("truncated mail")
	}
	v := c.b[c.off : c.off+n]
	c.off += n
	return v, nil
}
func (c *mailCursor) u32() (uint32, error) {
	b, e := c.take(4)
	if e != nil {
		return 0, e
	}
	return binary.LittleEndian.Uint32(b), nil
}
func (c *mailCursor) text(max int) (string, error) {
	n, e := c.u32()
	if e != nil || n >= uint32(max) {
		return "", fmt.Errorf("mail text length")
	}
	b, e := c.take(int(n))
	if e != nil {
		return "", e
	}
	out, e := simplifiedchinese.GBK.NewDecoder().Bytes(b)
	if e != nil || bytes.IndexByte(b, 0) >= 0 {
		return "", fmt.Errorf("mail text encoding")
	}
	back, e := simplifiedchinese.GBK.NewEncoder().Bytes(out)
	if e != nil || !bytes.Equal(back, b) {
		return "", fmt.Errorf("invalid mail text")
	}
	return string(out), nil
}
func (c *mailCursor) padding() error {
	if len(c.b)-c.off > 7 {
		return fmt.Errorf("extra mail fields")
	}
	for _, v := range c.b[c.off:] {
		if v != 0 {
			return fmt.Errorf("nonzero mail padding")
		}
	}
	return nil
}

// 55 sender1463ec690: dstr name,u32 gold,optional u8 count,
// rows(u8,u16,u32,u32),dstr text,u32 special,u8 global.
func DecodeMailSend(id uint16, b []byte) (MailSend, error) {
	var r MailSend
	c := mailCursor{b: b}
	var e error
	if id != 94 && id != 315 {
		return r, fmt.Errorf("not a mail send")
	}
	r.Recipient, e = c.text(20)
	if e != nil || strings.TrimSpace(r.Recipient) == "" {
		return r, fmt.Errorf("invalid recipient")
	}
	r.Gold, e = c.u32()
	if e != nil {
		return r, e
	}
	count := 1
	if id == 315 {
		v, e := c.take(1)
		if e != nil {
			return r, e
		}
		count = int(v[0])
	}
	for n := 0; n < count; n++ {
		row, e := c.take(11)
		if e != nil {
			return r, e
		}
		if !bytes.Equal(row, make([]byte, 11)) {
			r.Attachments++
			r.Items = append(r.Items, characters.MailAttachment{Space: row[0], Slot: binary.LittleEndian.Uint16(row[1:]), Template: binary.LittleEndian.Uint32(row[3:]), Count: binary.LittleEndian.Uint32(row[7:])})
		}
	}
	r.Body, e = c.text(512)
	if e != nil {
		return r, e
	}
	r.Special, e = c.u32()
	if e != nil {
		return r, e
	}
	v, e := c.take(1)
	if e != nil {
		return r, e
	}
	r.Global = v[0]
	if r.Global > 1 {
		return r, fmt.Errorf("unknown mail route")
	}
	return r, c.padding()
}
func DecodeMailRecipient(b []byte) (string, error) {
	c := mailCursor{b: b}
	name, e := c.text(20)
	if e != nil {
		return "", e
	}
	mode, e := c.take(1)
	if e != nil || mode[0] != 0 {
		return "", fmt.Errorf("unverified recipient query mode")
	}
	return name, c.padding()
}
func appendMailText(b []byte, s string, max int) ([]byte, error) {
	raw, e := simplifiedchinese.GBK.NewEncoder().Bytes([]byte(s))
	if e != nil || len(raw) >= max || bytes.IndexByte(raw, 0) >= 0 {
		return nil, fmt.Errorf("mail text outside native capacity")
	}
	return append(binary.LittleEndian.AppendUint32(b, uint32(len(raw))), raw...), nil
}

// 1456d7090 reads name, growth,u16 level,7 bytes then another dstring.
func MailRecipient(r characters.Role) ([]byte, error) {
	b, e := appendMailText([]byte{1}, r.Name, 20)
	if e != nil {
		return nil, e
	}
	b = append(b, r.Growth)
	b = binary.LittleEndian.AppendUint16(b, uint16(r.Level))
	b = append(b, r.Profession, 0, 1, 0, 0, 0, 0)
	return appendMailText(b, "", 16)
}
func MailOpen(count int) []byte { return binary.LittleEndian.AppendUint16([]byte{1, 0}, uint16(count)) }

// 145760d00 two-pass list: u64 mail IDs and 212-byte raw item rows.
// Text seed records have item/gold0; detail states1/2/3 are accepted at1457615c7.
func MailTextList(mails []characters.Mail) ([]byte, error) {
	if len(mails) > 255 {
		return nil, fmt.Errorf("mail page too large")
	}
	b := []byte{byte(len(mails)), 0}
	var e error
	for _, m := range mails {
		if m.ID == 0 || m.SenderID < 1 || m.SenderID > int64(^uint32(0)) {
			return nil, fmt.Errorf("invalid mail identity")
		}
		b = binary.LittleEndian.AppendUint64(b, m.ID)
		b = binary.LittleEndian.AppendUint32(b, uint32(m.SenderID))
		b, e = appendMailText(b, m.Sender, 30)
		if e != nil {
			return nil, e
		}
		if len(m.Assets.Items) > 1 {
			return nil, fmt.Errorf("multi attachment projection pending")
		}
		b = binary.LittleEndian.AppendUint32(b, m.Assets.Gold)
		var record ItemRecord
		var template, quantity uint32
		var flag byte
		if len(m.Assets.Items) == 1 {
			a := m.Assets.Items[0]
			template, quantity, flag = a.Template, a.Count, 1
			record = StoredItemRecord(characters.Item{Template: template, Quantity: quantity})
			if a.Equipment {
				record = EquipmentRecord(0, template, a.Durability)
			}
		}
		b = binary.LittleEndian.AppendUint32(b, template)
		b = append(b, flag)
		b = binary.LittleEndian.AppendUint32(b, quantity)
		b = append(b, make([]byte, 2+1+4+1+1+2)...)
		b = append(b, record[:]...)
		b = binary.LittleEndian.AppendUint32(b, 0)
		var claimID uint64
		if m.Assets.Gold > 0 || len(m.Assets.Items) > 0 {
			claimID = m.ID
		}
		b = binary.LittleEndian.AppendUint64(b, claimID)
		b = append(b, 0)
	}
	b = binary.LittleEndian.AppendUint16(b, 0)
	b = binary.LittleEndian.AppendUint16(b, uint16(len(mails)))
	for _, m := range mails {
		if m.State < 1 || m.State > 3 {
			return nil, fmt.Errorf("invalid mail state")
		}
		b = binary.LittleEndian.AppendUint64(b, m.ID)
		b = binary.LittleEndian.AppendUint32(b, uint32(m.SenderID))
		b, e = appendMailText(b, m.Sender, 30)
		if e != nil {
			return nil, e
		}
		b, e = appendMailText(b, m.Body, 512)
		if e != nil {
			return nil, e
		}
		b = binary.LittleEndian.AppendUint32(b, m.Created)
		b = binary.LittleEndian.AppendUint16(b, m.State)
		b = append(b, 0)
	}
	return b, nil
}
