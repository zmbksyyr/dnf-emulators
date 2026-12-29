package gamewire

import (
	"encoding/binary"
	"fmt"
)

// ChannelInfoSessionKeyBytes is the fixed size of the 14-slot session cipher
// key block installed by NOTI1 CHANNELINFO field3. It matches
// cryptoref.SessionKeyBytes and cnlogin56515.SessionKeyBytes (334 bytes).
const ChannelInfoSessionKeyBytes = 334

// ChannelInfo565Input is the input for the 56.5 NOTI1 CHANNELINFO payload.
//
// Layout evidence (DNF.exe 56.5.15.0, handler RVA 0x50dc7d0 / VA
// 0x1450DC7D0, parser RVA 0x93516b0):
//   - field2  varint  +0x60: handler gate; non-zero enters the success path.
//     The builder always writes 1 for normal channel information.
//   - field3  bytes   +0x48: 334-byte 14-slot session key block passed to
//     sub_14933BF70(singleton+184, ...); matches the keys returned by
//     cnlogin56515.GenerateBootstrap and used for every encrypted game frame.
//   - field5  uint32  +0x64: server time, stored at 0x1506E424C.
//   - field6  uint32  +0x68: random seed for the MT19937 at game+0x100568.
//   - field7  uint32  +0x6c: server ID, stored at 0x1506315AC.
//   - field8  uint32  +0x70: channel ID, stored at 0x1506315B0.
//   - field9  uint32  +0x74: server type 0..3, stored at 0x1506315B8;
//     >3 logs "[ERROR] Invalid Server Type : %d".
//   - field11 uint64  +0x78: time-sync value; low u32 is copied to
//     0x1506316C0, followed by time32/timeGetTime into +4/+8.
//   - field12 repeated strings +0x18: STUN server-1 address list
//     (CNRDUdpIdentify::OpenStunSocket/resetIPAddress). Empty list makes the
//     client fill "0.0.0.0".
//   - field13 uint32  +0x84: STUN server-1 port (u16 consumer).
//   - field14 uint32  +0x88: STUN server-2 port (u16 consumer).
//   - field30001 repeated strings +0x30: STUN server-2 address list.
//   - field30002 bool +0x90 (tag 90 D3 0E): raw byte stored at
//     game+0x100F38, checked by sub_1420BBAA0. When set, general C2S frame
//     DWORD at +7 is XORed with MT19937 output. Default false preserves the
//     existing channelprobe traffic.
//
// Empty optional fields (STUN lists, zero ports, PacketCipher=false) are
// omitted; the parser/handler defaults match an absent field.
type ChannelInfo565Input struct {
	SessionKeys []byte
	ServerTime  uint32
	RandomSeed  uint32
	ServerID    uint32
	ChannelID   uint32
	ServerType  uint32
	TimeSync    uint64
	STUNServer1 []string
	STUNPort1   uint32
	STUNPort2   uint32
	STUNServer2 []string
	MTPacketXOR bool
}

// ChannelInfo565 builds the NOTI1 CHANNELINFO protobuf payload for the 56.5
// client. Field numbers and wire types are taken from the parser jump table at
// RVA 0x93516b0 and the handler field reads at RVA 0x50dc7d0.
func ChannelInfo565(in ChannelInfo565Input) ([]byte, error) {
	if len(in.SessionKeys) != ChannelInfoSessionKeyBytes {
		return nil, fmt.Errorf("channelinfo565 session keys: got %d bytes, want %d", len(in.SessionKeys), ChannelInfoSessionKeyBytes)
	}
	if in.ServerID == 0 || in.ServerID > 0xffff {
		return nil, fmt.Errorf("channelinfo565 invalid server id %d", in.ServerID)
	}
	if in.ChannelID == 0 || in.ChannelID > 0xffff {
		return nil, fmt.Errorf("channelinfo565 invalid channel id %d", in.ChannelID)
	}
	if in.ServerType > 3 {
		return nil, fmt.Errorf("channelinfo565 invalid server type %d (want 0..3)", in.ServerType)
	}
	if in.STUNPort1 > 0xffff || in.STUNPort2 > 0xffff {
		return nil, fmt.Errorf("channelinfo565 stun ports out of u16 range: %d/%d", in.STUNPort1, in.STUNPort2)
	}
	for field, list := range map[string][]string{"field12": in.STUNServer1, "field30001": in.STUNServer2} {
		for i, s := range list {
			if len(s) == 0 || len(s) > 255 {
				return nil, fmt.Errorf("channelinfo565 %s[%d] length %d invalid (want 1..255)", field, i, len(s))
			}
			for j := 0; j < len(s); j++ {
				if s[j] < 0x20 || s[j] == 0x7f {
					return nil, fmt.Errorf("channelinfo565 %s[%d] contains control byte 0x%02x", field, i, s[j])
				}
			}
		}
	}

	body := make([]byte, 0, 16+ChannelInfoSessionKeyBytes+len(in.STUNServer1)*24+len(in.STUNServer2)*24)
	body = appendVarintField(body, 2, 1) // success/active gate
	body = appendBytesField(body, 3, in.SessionKeys)
	body = appendVarintField(body, 5, uint64(in.ServerTime))
	body = appendVarintField(body, 6, uint64(in.RandomSeed))
	body = appendVarintField(body, 7, uint64(in.ServerID))
	body = appendVarintField(body, 8, uint64(in.ChannelID))
	body = appendVarintField(body, 9, uint64(in.ServerType))
	body = appendVarintField(body, 11, in.TimeSync)
	for _, s := range in.STUNServer1 {
		body = appendBytesField(body, 12, []byte(s))
	}
	if in.STUNPort1 != 0 {
		body = appendVarintField(body, 13, uint64(in.STUNPort1))
	}
	if in.STUNPort2 != 0 {
		body = appendVarintField(body, 14, uint64(in.STUNPort2))
	}
	for _, s := range in.STUNServer2 {
		body = appendBytesField(body, 30001, []byte(s))
	}
	if in.MTPacketXOR {
		body = appendVarintField(body, 30002, 1)
	}
	return body, nil
}

// ChannelInfo565Wire wraps a CHANNELINFO protobuf in the exact kind0/id1 wire
// shape consumed by sub_1420BC570. Unlike ordinary game commands, kind0/id1 is
// not run through the per-id cryptoref slots: its payload is a 4-byte
// little-endian plaintext length followed by protobuf, with the whole payload
// transformed by the inverse of the client's ROL8(b,6)^0xB5. The same encoder
// shape is used by BuildBootstrap for the initial kind0/id1 frame.
func ChannelInfo565Wire(body []byte) []byte {
	plain := make([]byte, 4, 4+len(body))
	binary.LittleEndian.PutUint32(plain, uint32(len(body)))
	plain = append(plain, body...)
	cipher := make([]byte, len(plain))
	for i, x := range plain {
		v := x ^ 0xb5
		cipher[i] = (v >> 6) | (v << 2)
	}
	return ServerFrame(0, 1, cipher)
}

func appendVarint(dst []byte, v uint64) []byte {
	for v >= 0x80 {
		dst = append(dst, byte(v)|0x80)
		v >>= 7
	}
	return append(dst, byte(v))
}

func appendTag(dst []byte, field uint32, wire uint64) []byte {
	return appendVarint(dst, uint64(field)<<3|wire)
}

func appendVarintField(dst []byte, field uint32, v uint64) []byte {
	dst = appendTag(dst, field, 0)
	return appendVarint(dst, v)
}

func appendBytesField(dst []byte, field uint32, data []byte) []byte {
	dst = appendTag(dst, field, 2)
	dst = appendVarint(dst, uint64(len(data)))
	return append(dst, data...)
}
