package protocol

import (
	"encoding/hex"
	"strings"
	"testing"
)

func TestGuildInfo70NativeReadOrder(t *testing.T) {
	// Synthetic independent layout vector, not a client capture or encoder.
	hexBody := `01000000 47 0102 0300 04 01000000 41 050607
 08000000 09000000 01000000 42 0a00 01000000 43
 0b000000 610000000000000000000000000000000000000000000000
 0c000000 620000000000000000000000000000000000000000000000
 0d000000 630000000000000000000000000000000000000000000000
 0e000000 640000000000000000000000000000000000000000000000
 0f000000 650000000000000000000000000000000000000000000000
 10000000 660000000000000000000000000000000000000000000000
 02 11 12000000 13 14000000 15 16000000 17 18000000
 19000000 1a 1b000000 1c000000 1d00 1e 1f 20000000 21 22000000
 23000000 24000000 25000000 26000000 27000000 28000000
 29000000 2a000000 2b000000
 2c2d2e 2f000000 30000000 31000000 32000000
 333435 36000000 37000000 38000000 39000000`
	p, err := hex.DecodeString(strings.Join(strings.Fields(hexBody), ""))
	if err != nil {
		t.Fatal(err)
	}
	out, err := DecodeGuildInfo70(p)
	if err != nil {
		t.Fatal(err)
	}
	if string(out.EncodedName) != "G" || out.HeaderFlags != [2]byte{1, 2} || out.HeaderWord != 3 || out.HeaderFlag != 4 ||
		string(out.EncodedText1) != "A" || out.Flags != [3]byte{5, 6, 7} || out.Values != [2]uint32{8, 9} ||
		string(out.EncodedText2) != "B" || out.Word != 10 || string(out.EncodedText3) != "C" {
		t.Fatalf("header: %+v", out)
	}
	for i, record := range out.FixedRecords {
		if record.Value != uint32(11+i) || record.EncodedText[0] != byte('a'+i) || record.EncodedText[23] != 0 {
			t.Fatalf("fixed record %d: %+v", i, record)
		}
	}
	if len(out.Records) != 2 || out.Records[1] != (GuildInfoCountedRecord{21, 22, 23, 24}) || out.Value != 25 || out.Flag != 26 ||
		out.Pair != [2]uint32{27, 28} || out.TailWord != 29 || out.TailFlag != 30 || out.ServerSelector != 31 ||
		out.ServerValue != 32 || out.ServerFlag != 33 || out.PackedValue != 34 || out.Triples != [2][3]uint32{{35, 36, 37}, {38, 39, 40}} ||
		out.TailValues != [3]uint32{41, 42, 43} || out.TailRecords[1] != (GuildInfoTailRecord{[3]byte{51, 52, 53}, [4]uint32{54, 55, 56, 57}}) {
		t.Fatalf("tail: %+v", out)
	}
	for n := 0; n < len(p); n++ {
		if _, err := DecodeGuildInfo70(p[:n]); err == nil {
			t.Fatalf("accepted truncation at %d", n)
		}
	}
	if _, err := DecodeGuildInfo70(append(p, 0)); err == nil {
		t.Fatal("accepted trailing bytes")
	}
	p[4] = 'Z'
	if string(out.EncodedName) != "G" {
		t.Fatal("snapshot aliases packet")
	}
}

func TestGuildInfo70CountCannotConsumeFixedTail(t *testing.T) {
	// Empty strings, zero count and fixed fields occupy exactly 303 bytes.
	p := make([]byte, 303)
	if _, err := DecodeGuildInfo70(p); err != nil {
		t.Fatal(err)
	}
	p[202] = 1
	if _, err := DecodeGuildInfo70(p); err == nil {
		t.Fatal("count consumed required fixed tail")
	}
}
