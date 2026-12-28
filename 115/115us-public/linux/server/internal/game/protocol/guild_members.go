package protocol

import (
	"encoding/binary"
	"fmt"
)

// GuildMembers67 is the success BODY consumed by ACK67's trampoline
// 0x145254240 -> 0x14527f3d0. It excludes the generic ACK header. Other callers
// (139/140/141) have different conditional headers/tails and are not accepted.
// Opaque fields retain their native widths; no guessed defaults or encoder are
// provided until their gameplay semantics and sources are verified.
type GuildMembers67 struct {
	GuildID          uint32
	EncodedGuildName []byte
	HeaderWord       uint16
	Members          []GuildMemberNativeRecord
}

type GuildMemberNativeRecord struct {
	NativeID             uint32
	EncodedName          []byte
	EncodedSecondaryName []byte
	Word                 uint16
	// Read at 0x14527f53c..0x14527f5af; the second byte is transformed by
	// 0x145efa920 before the client splits its job/growth bits. Preserve raw.
	PrefixFlags      [8]byte
	Value            uint32
	RawValue         [4]byte
	Flag             byte
	EncodedExtraName []byte
	// 0x14527f608, 62b, 644, 653. Bytes 1 and 2 land at member+0x18a/18b.
	DetailFlags [4]byte
	Values      [3]uint32
	TailFlag    byte
	TailValues  [4]uint32
}

type guildWireReader struct {
	data   []byte
	offset int
	err    error
}

func (r *guildWireReader) take(n int) []byte {
	if r.err != nil {
		return nil
	}
	if n < 0 || n > len(r.data)-r.offset {
		r.err = fmt.Errorf("guild body truncated at %d (need %d)", r.offset, n)
		return nil
	}
	p := r.data[r.offset : r.offset+n]
	r.offset += n
	return p
}
func (r *guildWireReader) byte() byte {
	p := r.take(1)
	if p == nil {
		return 0
	}
	return p[0]
}
func (r *guildWireReader) word() uint16 {
	p := r.take(2)
	if p == nil {
		return 0
	}
	return binary.LittleEndian.Uint16(p)
}
func (r *guildWireReader) dword() uint32 {
	p := r.take(4)
	if p == nil {
		return 0
	}
	return binary.LittleEndian.Uint32(p)
}
func (r *guildWireReader) text() []byte {
	if r.err != nil {
		return nil
	}
	p, rest, err := readGuildString(r.data[r.offset:])
	if err != nil {
		r.err = fmt.Errorf("guild text at %d: %w", r.offset, err)
		return nil
	}
	r.offset = len(r.data) - len(rest)
	return p
}

func DecodeGuildMembers67(p []byte, expectedGuildID uint32) (GuildMembers67, error) {
	var out GuildMembers67
	r := guildWireReader{data: p}
	out.GuildID = r.dword()
	if r.err != nil {
		return GuildMembers67{}, r.err
	}
	if expectedGuildID == 0 || out.GuildID != expectedGuildID {
		return GuildMembers67{}, fmt.Errorf("guild member body belongs to another guild")
	}
	out.EncodedGuildName = r.text()
	out.HeaderWord = r.word()
	count := int(r.word())
	if r.err != nil {
		return GuildMembers67{}, r.err
	}
	// Each record has 56 scalar bytes plus three LE32 string lengths.
	// Bound allocation by the actual packet, not a guessed gameplay member cap.
	if count > (len(p)-r.offset)/68 {
		return GuildMembers67{}, fmt.Errorf("guild member count exceeds body")
	}
	out.Members = make([]GuildMemberNativeRecord, 0, count)
	for range count {
		var m GuildMemberNativeRecord
		m.NativeID = r.dword()
		m.EncodedName = r.text()
		m.EncodedSecondaryName = r.text()
		m.Word = r.word()
		copy(m.PrefixFlags[:], r.take(8))
		m.Value = r.dword()
		copy(m.RawValue[:], r.take(4))
		m.Flag = r.byte()
		m.EncodedExtraName = r.text()
		copy(m.DetailFlags[:], r.take(4))
		for i := range m.Values {
			m.Values[i] = r.dword()
		}
		m.TailFlag = r.byte()
		for i := range m.TailValues {
			m.TailValues[i] = r.dword()
		}
		if r.err != nil {
			return GuildMembers67{}, r.err
		}
		out.Members = append(out.Members, m)
	}
	if r.offset != len(p) {
		return GuildMembers67{}, fmt.Errorf("guild member body has %d trailing bytes", len(p)-r.offset)
	}
	return out, nil
}
