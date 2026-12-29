package gamewire

import (
	"encoding/binary"
	"fmt"
	"sort"
)

// ActiveEvents565 builds the 56.5.15.0 NOTI108 (category 0, op 108) active
// event list body. Layout mirrors the CN 115 managed server's
// ActiveEventsCn115.BuildDetailed for plain entries:
//
//	u16 count
//	  per entry: u16 id, u32 color, bytes start(u32 len=0), bytes end(u32 len=0), u8 hasDetails=0
//	u8 0 terminator, then zero padding to a 4-byte boundary.
//
// The official client uses this list to decide which event-gated channels are
// open (ENABLE_CHANNEL_TAB_EVENT_ID / cs_channeldetails [open event]); without
// it the legion and raid channel tabs are greyed out.
func ActiveEvents565(ids []uint16) ([]byte, error) {
	if len(ids) > 65535 {
		return nil, fmt.Errorf("active events: too many ids (%d)", len(ids))
	}
	seen := make(map[uint16]bool, len(ids))
	uniq := make([]uint16, 0, len(ids))
	for _, id := range ids {
		if id == 0 || id > 10999 {
			return nil, fmt.Errorf("active events: invalid event id %d", id)
		}
		if seen[id] {
			return nil, fmt.Errorf("active events: duplicate event id %d", id)
		}
		seen[id] = true
		uniq = append(uniq, id)
	}
	sort.Slice(uniq, func(i, j int) bool { return uniq[i] < uniq[j] })
	body := make([]byte, 0, 2+len(uniq)*15+8)
	body = binary.LittleEndian.AppendUint16(body, uint16(len(uniq)))
	for _, id := range uniq {
		body = binary.LittleEndian.AppendUint16(body, id)
		body = binary.LittleEndian.AppendUint32(body, 0) // color
		body = binary.LittleEndian.AppendUint32(body, 0) // start message length
		body = binary.LittleEndian.AppendUint32(body, 0) // end message length
		body = append(body, 0)                           // has details
	}
	body = append(body, 0) // terminator
	for len(body)%4 != 0 {
		body = append(body, 0)
	}
	return body, nil
}
