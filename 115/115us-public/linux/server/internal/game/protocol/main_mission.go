package protocol

import (
	"encoding/binary"
	"fmt"
)

// Native evidence: analysis/tasks/main-mission-blank-20261022.md and
// main-mission-implementation-20261022.md. These are logical payload sizes,
// excluding transport padding. Do not transmit the captured trailing memory.
const (
	MainMissionCommand      uint16 = 1982
	MainMissionWeeklyNotice uint16 = 2164
	MainMissionDailyNotice  uint16 = 2165
	MainMissionRequestSize         = 37
	MainMissionDailySize           = 222
	MainMissionWeeklySize          = 201
)

// Native send 0x1427F3E40 copies 37 bytes. Prefix[13] is not a role identity:
// native callsites leave it opaque. Only action/arguments are decoded here.
type MainMissionRequest struct {
	Action    uint32
	Index     int32
	Arguments [4]int32
}

func DecodeMainMissionRequest(payload []byte) (MainMissionRequest, error) {
	var r MainMissionRequest
	if len(payload) < MainMissionRequestSize {
		return r, fmt.Errorf("short main mission request: %d", len(payload))
	}
	r.Action = binary.LittleEndian.Uint32(payload[13:17])
	r.Index = int32(binary.LittleEndian.Uint32(payload[17:21]))
	for i := range r.Arguments {
		r.Arguments[i] = int32(binary.LittleEndian.Uint32(payload[21+i*4 : 25+i*4]))
	}
	return r, nil
}

// The native success branch (0x1427F05B0) reads 12 bytes after the success
// byte. Error is a business result; Action releases the client's pending gate.
func MainMissionReply(action, result, auxiliary uint32) []byte {
	p := make([]byte, 13)
	p[0] = 1
	binary.LittleEndian.PutUint32(p[1:5], action)
	binary.LittleEndian.PutUint32(p[5:9], result)
	binary.LittleEndian.PutUint32(p[9:13], auxiliary)
	return p
}

type MainMissionSlot struct {
	ID       int32
	Counters [8]int32
	Claimed  int32
	// The native consumer copies both values, but their business semantics are
	// not established. Never derive them merely from the category "Limit".
	Native40, Native44 int32
}

// Headers remain opaque deliberately: current evidence establishes widths and
// points/reward fields, not every header field's meaning or update lifecycle.
// Gateway initialization is blocked until those remaining semantics are proven.
type MainMissionDailyInfo struct {
	Header [30]byte
	Slots  [4]MainMissionSlot
}
type MainMissionWeeklyInfo struct {
	Header [9]byte
	Slots  [4]MainMissionSlot
}

func DecodeMainMissionDaily(payload []byte) (MainMissionDailyInfo, error) {
	var info MainMissionDailyInfo
	if len(payload) < MainMissionDailySize {
		return info, fmt.Errorf("short daily main mission info: %d", len(payload))
	}
	copy(info.Header[:], payload[:30])
	info.Slots = decodeMainMissionSlots(payload[30:MainMissionDailySize])
	return info, nil
}
func DecodeMainMissionWeekly(payload []byte) (MainMissionWeeklyInfo, error) {
	var info MainMissionWeeklyInfo
	if len(payload) < MainMissionWeeklySize {
		return info, fmt.Errorf("short weekly main mission info: %d", len(payload))
	}
	copy(info.Header[:], payload[:9])
	info.Slots = decodeMainMissionSlots(payload[9:MainMissionWeeklySize])
	return info, nil
}
func decodeMainMissionSlots(p []byte) (slots [4]MainMissionSlot) {
	for i := range slots {
		row := p[i*48 : (i+1)*48]
		s := &slots[i]
		s.ID = int32(binary.LittleEndian.Uint32(row[:4]))
		for j := range s.Counters {
			s.Counters[j] = int32(binary.LittleEndian.Uint32(row[4+j*4 : 8+j*4]))
		}
		s.Claimed = int32(binary.LittleEndian.Uint32(row[36:40]))
		s.Native40 = int32(binary.LittleEndian.Uint32(row[40:44]))
		s.Native44 = int32(binary.LittleEndian.Uint32(row[44:48]))
	}
	return slots
}

func (info MainMissionDailyInfo) Payload() []byte {
	p := make([]byte, MainMissionDailySize)
	copy(p, info.Header[:])
	encodeMainMissionSlots(p[30:], info.Slots)
	return p
}
func (info MainMissionWeeklyInfo) Payload() []byte {
	p := make([]byte, MainMissionWeeklySize)
	copy(p, info.Header[:])
	encodeMainMissionSlots(p[9:], info.Slots)
	return p
}
func encodeMainMissionSlots(p []byte, slots [4]MainMissionSlot) {
	for i, s := range slots {
		row := p[i*48 : (i+1)*48]
		binary.LittleEndian.PutUint32(row[:4], uint32(s.ID))
		for j, n := range s.Counters {
			binary.LittleEndian.PutUint32(row[4+j*4:8+j*4], uint32(n))
		}
		binary.LittleEndian.PutUint32(row[36:40], uint32(s.Claimed))
		binary.LittleEndian.PutUint32(row[40:44], uint32(s.Native40))
		binary.LittleEndian.PutUint32(row[44:48], uint32(s.Native44))
	}
}
