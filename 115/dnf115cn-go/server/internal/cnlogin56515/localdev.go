package cnlogin56515

import (
	"encoding/binary"
	"fmt"
)

// LocalTestAccount is an isolated, in-memory development account used only by
// cnloginprobe. It is not a persistent official account and is never written to
// the dnflocal database. The wire login fields stay whatever the client sent;
// this record only supplies a local roster for post-login bring-up.
type LocalTestAccount struct {
	AccountName string
	ActorID     uint16
	Slot        uint16
	RoleName    string
	CreatedUnix uint32
}

// RegisterLocalTestAccount provisions one ephemeral account with one minimal
// level-1 role for the isolated probe. Names are ASCII so the first trial does
// not depend on external encoding packages.
func RegisterLocalTestAccount(accountName, roleName string) (*LocalTestAccount, error) {
	if !validLocalName(accountName, 30) {
		return nil, fmt.Errorf("local test account name invalid")
	}
	if !validLocalName(roleName, 15) {
		return nil, fmt.Errorf("local test role name invalid")
	}
	return &LocalTestAccount{
		AccountName: accountName, ActorID: 1, Slot: 0, RoleName: roleName, CreatedUnix: 1797847200, // fixed UTC unix for repeatable tests
	}, nil
}

func validLocalName(s string, max int) bool {
	if len(s) < 1 || len(s) > max {
		return false
	}
	for i := 0; i < len(s); i++ {
		c := s[i]
		if !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '_') {
			return false
		}
	}
	return true
}

// Roster returns the CN reader shape used by existing dnflocal
// characters.EmptyList/List: two mode flags, three slot words, one dword, row
// count, then the role rows and ten-byte tail. The single role has no worn
// appearance rows, ordinary mode, level 1, 100 fatigue and zero stand slot.
func (a *LocalTestAccount) Roster() []byte {
	b := make([]byte, 15)
	b[0] = 2
	binary.LittleEndian.PutUint16(b[3:5], 32)
	binary.LittleEndian.PutUint16(b[5:7], 32)
	binary.LittleEndian.PutUint16(b[13:15], 1)
	rowStart := len(b)
	b = binary.LittleEndian.AppendUint16(b, a.Slot)
	b = binary.LittleEndian.AppendUint32(b, uint32(len(a.RoleName)))
	b = append(b, a.RoleName...)
	b = append(b, 0, 0)          // two nested metadata bytes
	b = append(b, 0, 0, 1, 0, 0) // profession 0, growth 0, level 1, reserved
	b = append(b, 0)             // zero worn appearance rows
	b = append(b, make([]byte, 8)...)
	b = append(b, 0) // scalar, flags, cosmetic count
	b = append(b, make([]byte, 8)...)
	b = append(b, make([]byte, 4+4+1+4+3)...)
	b = append(b, 0x03) // display-state bits
	b = append(b, make([]byte, 6+28+4+2+3+16)...)
	// StandSlot is written at the same name-relative position as characters.List.
	// With no appearance rows its index is rowStart+88+len(name).
	b[rowStart+88+len(a.RoleName)] = 0
	b = binary.LittleEndian.AppendUint16(b, 100) // remaining fatigue
	b = binary.LittleEndian.AppendUint16(b, 0)   // bonus fatigue
	b = append(b, make([]byte, 4+1)...)
	b = append(b, 1, 0)
	b = append(b, make([]byte, 8)...)
	return b
}

// SelectAck returns the CN selection-success plaintext from the existing
// dnflocal characters.SelectSuccess shape for a fresh ordinary level-1 role.
// The client must still acknowledge/request world entry separately.
func (a *LocalTestAccount) SelectAck() []byte {
	b := []byte{1}
	u32 := func(v uint32) { b = binary.LittleEndian.AppendUint32(b, v) }
	u16 := func(v uint16) { b = binary.LittleEndian.AppendUint16(b, v) }
	u32(0)
	u32(a.CreatedUnix)
	u16(a.ActorID)
	u16(0) // fatigue used
	u16(100)
	u16(0)
	b = append(b, 0)
	u32(0) // no premium entries
	for i := 0; i < 30; i++ {
		u16(0xffff)
		u32(0)
	}
	u32(0) // overflow active quests
	for i := 0; i < 4; i++ {
		u32(0)
	}
	u32(0)
	b = append(b, 0) // tutorial count zero (no flag31 stored)
	u16(0)
	u16(0)
	b = append(b, 0)
	u16(0)
	b = append(b, 0)
	b = append(b, 0)
	u32(0)
	return b
}

// SelectAckExpanded keeps the verified old prefix and provides zero-filled
// room for fields added by the newer CN client. The old 240-byte reply caused
// the live 56.5.15.0 client to report CMD217 referring to command 4, which the
// older server notes identify as a short-read/packet-overflow report.
func (a *LocalTestAccount) SelectAckExpanded(total int) []byte {
	b := a.SelectAck()
	if total <= len(b) {
		return b
	}
	return append(b, make([]byte, total-len(b))...)
}

// CeraBalanceZero is the existing cn gamewire.CeraBalance(0,0,0) shape:
// success marker followed by three little-endian u32 balances. It is pushed
// as NOTI53 (kind=0,id=53) when the client asks CMD63.
func CeraBalanceZero() []byte {
	return append([]byte{1}, make([]byte, 12)...)
}

// ShopPurchaseCountsEmpty is the existing cn gamewire.ShopPurchaseCounts(nil)
// shape: success marker followed by six zero section counters (24 bytes).
// It answers CMD707 and contains no invented purchase limits.
func ShopPurchaseCountsEmpty() []byte {
	return append([]byte{1}, make([]byte, 24)...)
}

// ActorBasic returns the minimal ordinary-role NOTI2 body following the
// existing dnflocal gamewire.UserInfoBasic layout for this ASCII-named level-1
// role: actor id 1, profession 0, growth 0, mode 0. The two opaque blocks are
// the parser-verified all-zero empty-equipment state for this role shape.
func (a *LocalTestAccount) ActorBasic() []byte {
	name := []byte(a.RoleName)
	b := make([]byte, 442+len(name))
	b[0] = 0
	b[1] = 1
	binary.LittleEndian.PutUint16(b[169:], a.ActorID)
	binary.LittleEndian.PutUint32(b[171:], uint32(len(name)))
	copy(b[175:], name)
	off := 175 + len(name)
	b[off] = 0     // profession: ordinary sword fighter
	b[off+1] = 0   // growth
	b[off+2] = 1   // level
	b[off+130] = 0 // odyssey mode
	b[241+len(name)] = 1
	b[272+len(name)] = 1
	b[286+len(name)] = 255
	return b
}

// HandleSelectRequest accepts only the exact fresh-role selection shape:
// little-endian slot followed by twelve zero option bytes.
func (a *LocalTestAccount) HandleSelectRequest(plain []byte) (bool, error) {
	if len(plain) != 16 {
		return false, fmt.Errorf("select length %d, want 16", len(plain))
	}
	for _, v := range plain[4:] {
		if v != 0 {
			return false, fmt.Errorf("nonzero select options")
		}
	}
	return binary.LittleEndian.Uint32(plain[:4]) == uint32(a.Slot), nil
}
