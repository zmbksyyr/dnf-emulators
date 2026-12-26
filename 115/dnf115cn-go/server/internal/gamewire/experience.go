package gamewire

import "encoding/binary"

// Current CN NOTI37 reads level, 64-bit total XP, two SP/TP trees and
// optional counters. The current CN self branch is 86 bytes, validated
// with145725b30; the older DFO82-byte shape is missing a u32.
func Experience(level byte, total uint64, sp uint16) []byte {
	return ExperiencePoints(level, total, [2]uint16{sp, sp})
}
func ExperiencePoints(level byte, total uint64, sp [2]uint16) []byte {
	b := make([]byte, 86)
	b[0] = level
	binary.LittleEndian.PutUint64(b[1:], total)
	binary.LittleEndian.PutUint16(b[13:], sp[0])
	binary.LittleEndian.PutUint16(b[15:], sp[1])
	return b
}
