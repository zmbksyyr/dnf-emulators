package protocol

import (
	"bytes"
	"encoding/binary"
	"fmt"
)

const CharacterBindContentsNotice uint16 = 2623

// 0x1452C9220 reads groupCount:u32, then for each group rowCount:u32 and
// rows {byte, nameLength:u32, nameBytes, value28:u32, value2C:u32}. It assigns
// group zero to MainMission's roster via 0x1427F3F20. Names use the existing
// client ANSI conversion; callers must use the server's verified name encoder.
// Raw names/values deliberately avoid assigning unproven gameplay semantics.
type CharacterBindRow struct {
	NativeByte         byte
	Name               []byte
	Native28, Native2C uint32
}
type CharacterBindContents struct{ Groups [][]CharacterBindRow }

// DecodeCharacterBindContents returns consumed bytes so transport padding can
// be removed without assuming it is zero. Bounds follow the available payload;
// name storage is a native 260-byte buffer (0x1452C92F8).
func DecodeCharacterBindContents(payload []byte) (CharacterBindContents, int, error) {
	var out CharacterBindContents
	pos := 0
	read32 := func() (uint32, error) {
		if len(payload)-pos < 4 {
			return 0, fmt.Errorf("short character binding payload")
		}
		v := binary.LittleEndian.Uint32(payload[pos : pos+4])
		pos += 4
		return v, nil
	}
	groups, err := read32()
	if err != nil {
		return out, 0, err
	}
	if uint64(groups) > uint64(len(payload)-pos)/4 {
		return out, 0, fmt.Errorf("character binding group count exceeds payload")
	}
	out.Groups = make([][]CharacterBindRow, int(groups))
	for i := range out.Groups {
		count, e := read32()
		if e != nil {
			return CharacterBindContents{}, 0, e
		}
		if uint64(count) > uint64(len(payload)-pos)/13 {
			return CharacterBindContents{}, 0, fmt.Errorf("character binding row count exceeds payload")
		}
		for j := uint32(0); j < count; j++ {
			if len(payload)-pos < 1 {
				return CharacterBindContents{}, 0, fmt.Errorf("short character binding row")
			}
			r := CharacterBindRow{NativeByte: payload[pos]}
			pos++
			n, e := read32()
			if e != nil {
				return CharacterBindContents{}, 0, e
			}
			if n == 0 || n >= 260 || uint64(n)+8 > uint64(len(payload)-pos) {
				return CharacterBindContents{}, 0, fmt.Errorf("invalid character binding name length")
			}
			r.Name = bytes.Clone(payload[pos : pos+int(n)])
			pos += int(n)
			if bytes.IndexByte(r.Name, 0) >= 0 {
				return CharacterBindContents{}, 0, fmt.Errorf("embedded null in binding name")
			}
			if r.Native28, e = read32(); e != nil {
				return CharacterBindContents{}, 0, e
			}
			if r.Native2C, e = read32(); e != nil {
				return CharacterBindContents{}, 0, e
			}
			out.Groups[i] = append(out.Groups[i], r)
		}
	}
	return out, pos, nil
}

func (info CharacterBindContents) Payload() ([]byte, error) {
	if uint64(len(info.Groups)) > uint64(^uint32(0)) {
		return nil, fmt.Errorf("too many binding groups")
	}
	var out []byte
	out = binary.LittleEndian.AppendUint32(out, uint32(len(info.Groups)))
	for _, group := range info.Groups {
		if uint64(len(group)) > uint64(^uint32(0)) {
			return nil, fmt.Errorf("too many binding rows")
		}
		out = binary.LittleEndian.AppendUint32(out, uint32(len(group)))
		for _, r := range group {
			if len(r.Name) == 0 || len(r.Name) >= 260 || bytes.IndexByte(r.Name, 0) >= 0 {
				return nil, fmt.Errorf("invalid binding name")
			}
			out = append(out, r.NativeByte)
			out = binary.LittleEndian.AppendUint32(out, uint32(len(r.Name)))
			out = append(out, r.Name...)
			out = binary.LittleEndian.AppendUint32(out, r.Native28)
			out = binary.LittleEndian.AppendUint32(out, r.Native2C)
		}
	}
	return out, nil
}
