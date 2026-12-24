//go:build windows

package mempatch

import "syscall"

const ProcessName = "DFO.exe"
const expectedImageBase = 0x140000000

var originalClamp = []byte{0xF2, 0x0F, 0x5F, 0x05, 0x32, 0x6F, 0x8D, 0x04}

type Session struct {
	pid    uint32
	handle syscall.Handle
	base   uint64
}

func AttachRaw(pid uint32) (*Session, error) {
	h, e := openProcess(pid)
	if e != nil {
		return nil, e
	}
	b, e := moduleBase(pid, ProcessName)
	if e != nil {
		closeHandle(h)
		return nil, e
	}
	return &Session{pid: pid, handle: h, base: b}, nil
}
func (s *Session) Alive() bool { return processAliveHandle(s.handle) }
func (s *Session) Close()      { closeHandle(s.handle); s.handle = 0 }

const attrValueXOR = 0x1f2a025c
const attrValueSub = 4

func DecryptAttrValue(raw uint32) int32   { return int32(raw^attrValueXOR) - attrValueSub }
func EncryptAttrValue(plain int32) uint32 { return uint32(plain+attrValueSub) ^ attrValueXOR }

func DecryptAttr64(raw uint64) uint64   { return (raw ^ 0x1f2a015c4bfa2b1c) - 8 }
func EncryptAttr64(plain uint64) uint64 { return (plain + 8) ^ 0x1f2a015c4bfa2b1c }
