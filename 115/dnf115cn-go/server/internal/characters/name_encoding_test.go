package characters

import (
	"bytes"
	"context"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestChineseNameRoundtripAcrossCreateAndReload(t *testing.T) {
	raw := []byte{0xd3, 0xc2, 0xca, 0xbf}
	packet := binary.LittleEndian.AppendUint32(nil, uint32(len(raw)))
	packet = append(packet, raw...)
	name, n, e := NameRequest(packet)
	if e != nil || name != "勇士" || n != 8 {
		t.Fatalf("name %q n%d e%v", name, n, e)
	}
	s, e := Open(filepath.Join(t.TempDir(), "names.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	r, e := s.Create(context.Background(), name, 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	r.StandSlot = 2
	body, e := List([]Role{r})
	if e != nil {
		t.Fatal(e)
	}
	if !bytes.Equal(body[21:25], raw) || binary.LittleEndian.Uint32(body[17:]) != 4 || body[15+88+4] != 2 {
		t.Fatal("roster wire length/standing mismatch")
	}
	ack := CreateSuccess(r.Slot, name)
	if !bytes.Equal(ack[7:], raw) {
		t.Fatal("create ACK encoding")
	}
	roles, e := s.List(context.Background())
	if e != nil || roles[0].Name != name {
		t.Fatal("stored Unicode did not roundtrip")
	}
	if _, _, e = NameRequest([]byte{1, 0, 0, 0, 0x81}); e == nil {
		t.Fatal("truncated multibyte accepted")
	}
}
