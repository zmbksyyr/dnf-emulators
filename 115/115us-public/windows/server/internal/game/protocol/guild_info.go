package protocol

import "fmt"

// GuildInfo70 preserves the NOTI70 body consumed at 0x145307f60..0x145308a65.
// Names describe layout only where the gameplay meaning is not established.
// This is a read-only evidence decoder, not a model for constructing packets:
// valid initial values, source mappings and delivery order remain unverified.
type GuildInfo70 struct {
	EncodedName    []byte
	HeaderFlags    [2]byte
	HeaderWord     uint16
	HeaderFlag     byte
	EncodedText1   []byte
	Flags          [3]byte
	Values         [2]uint32
	EncodedText2   []byte
	Word           uint16
	EncodedText3   []byte
	FixedRecords   [6]GuildInfoFixedRecord
	Records        []GuildInfoCountedRecord
	Value          uint32
	Flag           byte
	Pair           [2]uint32
	TailWord       uint16
	TailFlag       byte
	ServerSelector byte
	ServerValue    uint32
	ServerFlag     byte
	PackedValue    uint32
	Triples        [2][3]uint32
	TailValues     [3]uint32
	TailRecords    [2]GuildInfoTailRecord
}

type GuildInfoFixedRecord struct {
	Value uint32
	// Native conversion scans from record+4 for NUL. Preserve all 24 bytes;
	// do not equate a structurally decodable record with client-safe text.
	EncodedText [24]byte
}

type GuildInfoCountedRecord struct {
	Flag1  byte
	Value1 uint32
	Flag2  byte
	Value2 uint32
}

type GuildInfoTailRecord struct {
	Flags  [3]byte
	Values [4]uint32
}

func DecodeGuildInfo70(p []byte) (GuildInfo70, error) {
	var out GuildInfo70
	r := guildWireReader{data: p}
	out.EncodedName = r.text()
	copy(out.HeaderFlags[:], r.take(2))
	out.HeaderWord = r.word()
	out.HeaderFlag = r.byte()
	out.EncodedText1 = r.text()
	copy(out.Flags[:], r.take(3))
	for i := range out.Values {
		out.Values[i] = r.dword()
	}
	out.EncodedText2 = r.text()
	out.Word = r.word()
	out.EncodedText3 = r.text()
	// 0x14530843b reads exactly 168 bytes; the consumer advances by 28
	// for six records (0x145308571/575), independently of the later count.
	for i := range out.FixedRecords {
		out.FixedRecords[i].Value = r.dword()
		copy(out.FixedRecords[i].EncodedText[:], r.take(24))
	}
	count := int(r.byte())
	if r.err != nil {
		return GuildInfo70{}, r.err
	}
	// The remainder has 100 fixed bytes after count*10. Reserve those bytes
	// before allocating; this is a wire bound, not a gameplay capacity rule.
	remaining := len(p) - r.offset
	if remaining < 100 || count > (remaining-100)/10 {
		return GuildInfo70{}, fmt.Errorf("guild info count or fixed tail exceeds body")
	}
	out.Records = make([]GuildInfoCountedRecord, count)
	for i := range out.Records {
		out.Records[i] = GuildInfoCountedRecord{Flag1: r.byte(), Value1: r.dword(), Flag2: r.byte(), Value2: r.dword()}
	}
	out.Value = r.dword()
	out.Flag = r.byte()
	for i := range out.Pair {
		out.Pair[i] = r.dword()
	}
	out.TailWord = r.word()
	out.TailFlag = r.byte()
	out.ServerSelector = r.byte()
	out.ServerValue = r.dword()
	out.ServerFlag = r.byte()
	out.PackedValue = r.dword()
	for i := range out.Triples {
		for j := range out.Triples[i] {
			out.Triples[i][j] = r.dword()
		}
	}
	for i := range out.TailValues {
		out.TailValues[i] = r.dword()
	}
	for i := range out.TailRecords {
		copy(out.TailRecords[i].Flags[:], r.take(3))
		for j := range out.TailRecords[i].Values {
			out.TailRecords[i].Values[j] = r.dword()
		}
	}
	if r.err != nil {
		return GuildInfo70{}, r.err
	}
	if r.offset != len(p) {
		return GuildInfo70{}, fmt.Errorf("guild info body has %d trailing bytes", len(p)-r.offset)
	}
	return out, nil
}
