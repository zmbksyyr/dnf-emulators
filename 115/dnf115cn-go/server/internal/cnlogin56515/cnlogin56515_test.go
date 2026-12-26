package cnlogin56515

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"errors"
	"testing"

	"dnflocal/internal/cryptoref"
)

const capturedToken = "AiiluEXo0wBKbPVxN3BLDybz9flz6DWQAlG5IDGAy4EBslQ5qNZxA3foI98ahacJG"
const capturedCipherHex = "ae8b043f227e0b01cf54807e5a4a7231c6415a83c54978a1d9386e6973b84a63098e5d36165d63e5f39202c7b6aaa4fcaa4ddc59e45e4bdddaa93c05b1c4a2821ae7fd320c3cbcab02610ce9916c557016f7b553d3412a56fd1f36dbc158592741023192eddc7a02a2f7c74713f42d14"
const capturedKeyHex = "9597b4dc8801d712dff83c5734c17896"

func appendU32(dst []byte, v uint32) []byte {
	return binary.LittleEndian.AppendUint32(dst, v)
}

func appendCounted(dst, value []byte) []byte {
	dst = appendU32(dst, uint32(len(value)))
	return append(dst, value...)
}

func padTo(dst []byte, alignment int) []byte {
	for len(dst)%alignment != 0 {
		dst = append(dst, 0)
	}
	return dst
}

func buildGate2496Plain(token string) []byte {
	var b []byte
	for i := 0; i < 3; i++ {
		b = appendCounted(b, nil)
	}
	b = append(b, make([]byte, 8)...) // opaque u64 = 0
	b = appendCounted(b, nil)
	b = appendCounted(b, nil)
	b = append(b, 0, 1)
	b = appendCounted(b, nil)
	b = appendCounted(b, []byte(token))
	return padTo(b, 16)
}

func buildGate1554Plain(account string, flag, capacity, environment byte) []byte {
	b := appendCounted(nil, []byte(account))
	b = append(b, flag, capacity, environment)
	return padTo(b, 16)
}

func buildLogin1Plain(account string) []byte {
	return buildLogin1PlainWithProvider(account, ExpectedProvider)
}

func buildLogin1PlainWithProvider(account string, provider byte) []byte {
	b := appendCounted(nil, []byte(account))
	b = append(b, provider)
	b = appendCounted(b, []byte("local-ticket"))
	b = append(b, 0)
	b = appendCounted(b, []byte{0xAA, 0xBB})
	b = append(b, make([]byte, loginOpaqueBytes)...)
	for _, w := range []uint32{OfficialVersionMajor, OfficialVersionMinor} {
		b = appendU32(b, w)
	}
	b = binary.LittleEndian.AppendUint16(b, DevelopmentServerCode)
	b = append(b, 0) // address count
	b = append(b, 0) // final flag
	return padTo(b, 8)
}

func testSessionKeys(t *testing.T) []byte {
	t.Helper()
	keys := make([]byte, SessionKeyBytes)
	for i := range keys {
		keys[i] = byte((i*73 + 19) % 256)
	}
	return keys
}

func sealTestClient(t *testing.T, keys []byte, id uint16, plain []byte) []byte {
	t.Helper()
	ciphertext, err := cryptoref.EncryptPayload(keys, id, plain)
	if err != nil {
		t.Fatalf("client encrypt id %d: %v", id, err)
	}
	padded, err := cryptoref.DecryptPayload(keys, id, ciphertext)
	if err != nil {
		t.Fatalf("client padded plaintext id %d: %v", id, err)
	}
	header := make([]byte, ClientHeaderSize)
	header[0] = 1
	binary.LittleEndian.PutUint16(header[1:3], id)
	binary.LittleEndian.PutUint32(header[3:7], uint32(ClientHeaderSize+len(ciphertext)))
	checkInput := append(append([]byte(nil), header[11:13]...), padded...)
	binary.LittleEndian.PutUint32(header[7:11], ChecksumCN(checkInput))
	return append(header, ciphertext...)
}

func decryptServerReply(t *testing.T, keys []byte, reply []byte) (id uint16, plain []byte) {
	t.Helper()
	if len(reply) < ServerHeaderSize {
		t.Fatalf("short server reply %d", len(reply))
	}
	if reply[0] != 1 || binary.LittleEndian.Uint32(reply[3:7]) != uint32(len(reply)) {
		t.Fatalf("bad server header kind=%d size=%d actual=%d", reply[0], binary.LittleEndian.Uint32(reply[3:7]), len(reply))
	}
	if binary.LittleEndian.Uint32(reply[7:11]) != 0 || reply[15] != 0 {
		t.Fatalf("canonical server header has nonzero dword7/flags: %x", reply[:16])
	}
	id = binary.LittleEndian.Uint16(reply[1:3])
	if got, want := binary.LittleEndian.Uint32(reply[11:15]), ChecksumCN(reply[16:]); got != want {
		t.Fatalf("server CRC got %08x want %08x", got, want)
	}
	plain, err := cryptoref.DecryptPayload(keys, id, reply[16:])
	if err != nil {
		t.Fatalf("decrypt server reply id %d: %v", id, err)
	}
	return id, plain
}

func TestChecksumVectorsAndCaptured125(t *testing.T) {
	if got := ChecksumCN(nil); got != 0 {
		t.Fatalf("empty CRC=%08x", got)
	}
	plain := buildGate2496Plain(capturedToken)
	if len(plain) != 112 {
		t.Fatalf("plain length %d", len(plain))
	}
	if got, want := ChecksumCN(append([]byte{0, 0}, plain...)), uint32(0xea7e5922); got != want {
		t.Fatalf("seq+plain CRC got %08x want %08x", got, want)
	}
	if got, want := ChecksumCN(plain), uint32(0x9fb69371); got != want {
		t.Fatalf("plain CRC got %08x want %08x", got, want)
	}
	sum := sha256.Sum256(plain)
	if got := hex.EncodeToString(sum[:]); got != "0fad0c4ac16b705d7ce5ea421383ae79b983564c4fac5abac4579a886120606b" {
		t.Fatalf("plain SHA256=%s", got)
	}
	v, err := DecodeGate2496(plain)
	if err != nil {
		t.Fatalf("decode captured plaintext: %v", err)
	}
	wantLens := []int{0, 0, 0, 0, 0, 0, 65}
	for i, f := range v.Fields {
		if len(f) != wantLens[i] {
			t.Fatalf("field %d len=%d want=%d", i, len(f), wantLens[i])
		}
	}
	if string(v.Fields[6]) != capturedToken || v.OpaqueScalar != 0 || v.Flags != [2]byte{0, 1} {
		t.Fatalf("captured field mismatch token/opaque=%d/flags=%v", v.OpaqueScalar, v.Flags)
	}

	key16, _ := hex.DecodeString(capturedKeyHex)
	keys := make([]byte, SessionKeyBytes)
	copy(keys[124:140], key16)
	ciphertext, _ := hex.DecodeString(capturedCipherHex)
	gotPlain, err := cryptoref.DecryptPayload(keys, CommandGate2496, ciphertext)
	if err != nil {
		t.Fatalf("decrypt captured 112B: %v", err)
	}
	if !bytes.Equal(gotPlain, plain) {
		t.Fatalf("decrypted plaintext differs from trace-derived layout")
	}
	gotCipher, err := cryptoref.EncryptPayload(keys, CommandGate2496, plain)
	if err != nil {
		t.Fatalf("reencrypt captured 112B: %v", err)
	}
	if !bytes.Equal(gotCipher, ciphertext) {
		t.Fatalf("reencrypted ciphertext mismatch")
	}
}

func TestBootstrapOfficialShape(t *testing.T) {
	material := make([]byte, MaterialBytes)
	for i := range material {
		material[i] = byte((i*29 + 7) % 256)
	}
	label := []byte("dnflocal-local")
	wire, keys, err := BuildBootstrap(material, label)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(keys, material[:SessionKeyBytes]) {
		t.Fatal("returned session keys are not first 334 bytes")
	}
	if wire[0] != 0 || binary.LittleEndian.Uint16(wire[1:3]) != 1 || binary.LittleEndian.Uint32(wire[7:11]) != 0 || wire[15] != 0 {
		t.Fatalf("bad bootstrap header %x", wire[:16])
	}
	if len(wire) != int(binary.LittleEndian.Uint32(wire[3:7])) || binary.LittleEndian.Uint32(wire[11:15]) != ChecksumCN(wire[16:]) {
		t.Fatal("bad bootstrap length/CRC")
	}
	plain := make([]byte, len(wire)-16)
	for i, x := range wire[16:] {
		plain[i] = ((x >> 2) | (x << 6)) ^ 0xb5
	}
	if int(binary.LittleEndian.Uint32(plain[:4])) != len(plain)-4 {
		t.Fatalf("bootstrap length prefix=%d want=%d", binary.LittleEndian.Uint32(plain[:4]), len(plain)-4)
	}
	p := plain[4:]
	if !bytes.Equal(p[:2], []byte{0x10, 0x01}) || p[2] != 0x1a {
		t.Fatalf("bootstrap protobuf prefix %x", p[:3])
	}
	if p[3] != 0x80 || p[4] != 0x08 || !bytes.Equal(p[5:5+1024], material) {
		t.Fatal("bootstrap tag26 length/data mismatch")
	}
	tail := p[5+1024:]
	if len(tail) != 2+len(label) || tail[0] != 0x22 || int(tail[1]) != len(label) || !bytes.Equal(tail[2:], label) {
		t.Fatalf("bootstrap optional label mismatch: %x", tail)
	}
	wire2, keys2, err := GenerateBootstrap(nil)
	if err != nil || len(wire2) <= ServerHeaderSize || len(keys2) != SessionKeyBytes || bytes.Equal(keys, keys2) {
		t.Fatalf("GenerateBootstrap random output invalid: len=%d err=%v", len(wire2), err)
	}
	if _, _, err := BuildBootstrap(material[:1023], nil); err == nil {
		t.Fatal("accepted short material")
	}
}

func TestOfficialSessionFullSequence(t *testing.T) {
	keys := testSessionKeys(t)
	s, err := NewOfficialSession(keys, 22)
	if err != nil {
		t.Fatal(err)
	}
	if s.State() != "expect-2496" {
		t.Fatal(s.State())
	}
	requests := []struct {
		id    uint16
		plain []byte
	}{
		{2496, buildGate2496Plain(capturedToken)},
		{1554, buildGate1554Plain("local-dev-account", 0, 64, 11)},
		{1, buildLogin1Plain("local-dev-account")},
	}
	for i, req := range requests {
		raw := sealTestClient(t, keys, req.id, req.plain)
		reply, summary, err := s.Process(raw)
		if err != nil {
			t.Fatalf("step %d id=%d: %v", i, req.id, err)
		}
		if summary.Command != req.id {
			t.Fatalf("summary command=%d want=%d", summary.Command, req.id)
		}
		id, plain := decryptServerReply(t, keys, reply)
		if id != req.id {
			t.Fatalf("reply id=%d want=%d", id, req.id)
		}
		if i < 2 {
			if len(plain) != 16 || plain[0] != 1 {
				t.Fatalf("gate reply plaintext %x", plain)
			}
			for _, b := range plain[1:] {
				if b != 0 {
					t.Fatal("gate reply padding not zero")
				}
			}
		} else {
			if len(plain) != 4096 || plain[0] != 1 || plain[3] != 22 || plain[4] != 0 {
				t.Fatalf("login reply len=%d head=%x", len(plain), plain[:8])
			}
			if len(reply) != 16+4096 {
				t.Fatalf("login reply frame len=%d", len(reply))
			}
		}
	}
	if s.State() != "login-reply-sent" {
		t.Fatalf("state after full sequence: %s", s.State())
	}
	pvpReply, err := EncodeLoginReply(keys, 8)
	if err != nil {
		t.Fatal(err)
	}
	_, pvpPlain := decryptServerReply(t, keys, pvpReply)
	if pvpPlain[0] != 1 || pvpPlain[3] != 8 || pvpPlain[4] != 1 {
		t.Fatalf("PvP discriminator missing: %x", pvpPlain[:8])
	}
}

func TestOfficialSessionRejectsCorruptionAndOrder(t *testing.T) {
	keys := testSessionKeys(t)
	raw := sealTestClient(t, keys, 2496, buildGate2496Plain(capturedToken))
	badCRC := append([]byte(nil), raw...)
	badCRC[7] ^= 1
	s, _ := NewOfficialSession(keys, 22)
	if _, _, err := s.Process(badCRC); !errors.Is(err, ErrChecksum) {
		t.Fatalf("bad CRC error=%v", err)
	}
	s, _ = NewOfficialSession(keys, 22)
	outOfOrder := sealTestClient(t, keys, 1554, buildGate1554Plain("local", 0, 64, 9))
	if _, _, err := s.Process(outOfOrder); !errors.Is(err, ErrUnexpected) {
		t.Fatalf("out-of-order error=%v", err)
	}
	s, _ = NewOfficialSession(keys, 22)
	if _, _, err := s.Process(sealTestClient(t, keys, 2496, buildGate2496Plain(capturedToken))); err != nil {
		t.Fatal(err)
	}
	badEnv := buildGate1554Plain("local", 0, 64, 11)
	badEnv[len(badEnv)-1] = 12
	if _, _, err := s.Process(sealTestClient(t, keys, 1554, badEnv)); !errors.Is(err, ErrDecode) {
		t.Fatalf("bad environment error=%v", err)
	}
}

func TestIsolatedLocalAccountAndRoleShapes(t *testing.T) {
	a, err := RegisterLocalTestAccount("local_test01", "LocalTest")
	if err != nil {
		t.Fatal(err)
	}
	roster := a.Roster()
	if len(roster) != 150 {
		t.Fatalf("single-role roster len=%d want 150", len(roster))
	}
	if roster[0] != 2 || binary.LittleEndian.Uint16(roster[3:5]) != 32 ||
		binary.LittleEndian.Uint16(roster[5:7]) != 32 || binary.LittleEndian.Uint16(roster[13:15]) != 1 {
		t.Fatalf("roster header mismatch: %x", roster[:15])
	}
	if string(roster[21:30]) != "LocalTest" {
		t.Fatalf("role name offset mismatch: %x", roster[15:32])
	}
	ack := a.SelectAck()
	if len(ack) != 240 || ack[0] != 1 {
		t.Fatalf("select ack len=%d first=%d", len(ack), ack[0])
	}
	expanded := a.SelectAckExpanded(512)
	if len(expanded) != 512 || !bytes.Equal(expanded[:len(ack)], ack) {
		t.Fatalf("expanded select ack shape mismatch: len=%d", len(expanded))
	}
	if got := CeraBalanceZero(); len(got) != 13 || got[0] != 1 {
		t.Fatalf("cera balance shape: %x", got)
	}
	if got := ShopPurchaseCountsEmpty(); len(got) != 25 || got[0] != 1 {
		t.Fatalf("shop purchase counts shape: %x", got)
	}
	basic := a.ActorBasic()
	if len(basic) != 451 || basic[0] != 0 || basic[1] != 1 ||
		binary.LittleEndian.Uint16(basic[169:171]) != 1 ||
		string(basic[175:184]) != "LocalTest" || basic[184] != 0 || basic[186] != 1 {
		t.Fatalf("actor basic shape mismatch: len=%d prefix=%x", len(basic), basic[:8])
	}
	req := make([]byte, 16)
	if ok, err := a.HandleSelectRequest(req); err != nil || !ok {
		t.Fatalf("slot0 select rejected: ok=%v err=%v", ok, err)
	}
	req[0] = 1
	if ok, err := a.HandleSelectRequest(req); err != nil || ok {
		t.Fatalf("wrong slot accepted: ok=%v err=%v", ok, err)
	}
}
