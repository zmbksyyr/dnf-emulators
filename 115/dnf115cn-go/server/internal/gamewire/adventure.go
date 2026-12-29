package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"

	"golang.org/x/text/encoding/simplifiedchinese"
)

const (
	currentAdventureRosterCount     = 100
	currentAdventureRosterEntrySize = 52
	currentAdventureRawSize         = 5500
	currentAdventureTailSize        = 18
	currentAdventureRegisterResult  = 12
)

// AdventureCollectionRegistered 是当前 CMD2139 的成功应答体。
//
// 该命令的应答处理器不在通用注册表里:冒险图鉴内容模块 1440c9d20 用另一对注册函数
// (145e50470 命令 / 145e505f0 通知)登记自己的包号,其中 `mov edx,0x85b` 把 2139
// 绑到 1440c6360。1440c6360 先固定读 12 字节(读前预置 {u32 1, u64 2},说明这 12
// 字节全部来自包体),随后只有在第一个 u32 为 0 时才继续:关掉确认框、取出
// POPUP_WINDOW_TYPE_ADVENTURE_COLLECTION_WINDOW(0x213)并调用 141b562a0 重建
// 图鉴格位。第一个 u32 非 0 走失败分支(按 r8w 错误码弹提示),长度不足则读包器
// 147243b90 计数下溢并触发 CMD217 断线。
func AdventureCollectionRegistered() []byte {
	body := make([]byte, 1+currentAdventureRegisterResult)
	body[0] = 1
	return body
}

// AdventureInfoRequest is the decoded 16-byte CMD1395 request.
// Legacy 55.9 shape: u16 role id, u8 mode=2, 13 zero bytes.
// 56.5.15.0 run33 shape: u32 role id, 12 zero bytes
// (captured hex 03000000000000000000000000000000 for role 3).
type AdventureInfoRequest struct {
	RoleID  int64
	Mode    byte
	Version string
}

// DecodeAdventureInfoRequest distinguishes the legacy 55.9 request from the
// 565 request observed in run33. It does not assume a 565 response layout.
func DecodeAdventureInfoRequest(p []byte) (AdventureInfoRequest, error) {
	var r AdventureInfoRequest
	if len(p) != 16 {
		return r, fmt.Errorf("invalid adventure info request length %d", len(p))
	}
	zero := func(b []byte) bool {
		for _, v := range b {
			if v != 0 {
				return false
			}
		}
		return true
	}
	if binary.LittleEndian.Uint16(p[:2]) != 0 && p[2] == 2 && zero(p[3:]) {
		r.RoleID = int64(binary.LittleEndian.Uint16(p[:2]))
		r.Mode = 2
		r.Version = "legacy55"
		return r, nil
	}
	if binary.LittleEndian.Uint32(p[:4]) != 0 && zero(p[4:]) {
		r.RoleID = int64(binary.LittleEndian.Uint32(p[:4]))
		r.Mode = 0
		r.Version = "565"
		return r, nil
	}
	return r, fmt.Errorf("unrecognized adventure info request %x", p)
}

// AdventureInfo follows current class1/CMD1395 mode2. The class1 dispatcher
// consumes the leading success byte before 1440c6930 reads u32 mode. After the
// 5500-byte roster DSTR, 1440c6930 calls 1429cc500, which reads five additional
// zero-count/default fields with widths 4, 4, 4, 2, and 4 bytes. Omitting that
// 18-byte tail makes the receiver consume four cipher-padding bytes and then
// report exactly 14 bytes of packet overflow through CMD217.
func AdventureInfo(target uint16, roles []characters.Role) ([]byte, error) {
	if target == 0 || len(roles) > currentAdventureRosterCount {
		return nil, fmt.Errorf("invalid adventure roster")
	}
	raw := make([]byte, currentAdventureRawSize)
	for index, role := range roles {
		entry := raw[index*currentAdventureRosterEntrySize : (index+1)*currentAdventureRosterEntrySize]
		entry[0], entry[1] = role.Profession, role.Growth
		if role.ID <= 0 || role.ID > int64(^uint32(0)) {
			return nil, fmt.Errorf("invalid adventure character id")
		}
		binary.LittleEndian.PutUint32(entry[4:8], uint32(role.ID))
		name, err := simplifiedchinese.GB18030.NewEncoder().Bytes([]byte(role.Name))
		if err != nil {
			return nil, err
		}
		if len(name) > 29 {
			name = name[:29]
		}
		copy(entry[12:42], name)
		entry[42] = role.Level
		binary.LittleEndian.PutUint32(entry[48:52], uint32(role.Level))
	}
	for index := 0; index < currentAdventureRosterCount; index++ {
		raw[5200+index*3+2] = byte(index)
	}
	body := binary.LittleEndian.AppendUint32([]byte{1}, 2)
	body = append(body, 0)
	body = binary.LittleEndian.AppendUint32(body, 0)
	body = binary.LittleEndian.AppendUint16(body, target)
	body = binary.LittleEndian.AppendUint32(body, uint32(len(raw)))
	body = append(body, raw...)
	return append(body, make([]byte, currentAdventureTailSize)...), nil
}
