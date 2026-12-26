package gamewire

import (
	"encoding/binary"
	"fmt"
)

// NamespaceInitialization565 builds the 56.5 NOTI2435 identity payload.
//
// Live native evidence: the handler registered for NOTI2435 at RVA 0x50dddd0
// reads four u32 values. It stores the first at 0x1506315ac and the second at
// 0x1506315b0; the actor_basic local-actor branch compares those two globals
// with the server/channel bytes carried by the actor packet. Sending this
// notification before selection is required for that branch to register the
// local character instead of creating a non-registered remote-style actor.
//
// u32[2] stays zero. u32[3] is the channel row's declared type (the same
// value the login reply carries at payload[3]): the CN 56.5.15.0 reference
// edge fills it from the selected channel row's Type
// (cmd/wireprobe/channel_identity.go channelIdentity: p[12:] = ch.Type).
// channelType 0 keeps the historic 55.9 fixture shape (zeros in u32[3]).
func NamespaceInitialization565(serverID, channelID, channelType uint32) ([]byte, error) {
	if serverID == 0 || channelID == 0 || serverID > 0xffff || channelID > 0xffff {
		return nil, fmt.Errorf("invalid namespace identity server=%d channel=%d", serverID, channelID)
	}
	if channelType > 0xff {
		return nil, fmt.Errorf("invalid namespace channel type %d", channelType)
	}
	body := make([]byte, 16)
	binary.LittleEndian.PutUint32(body[0:4], serverID)
	binary.LittleEndian.PutUint32(body[4:8], channelID)
	binary.LittleEndian.PutUint32(body[8:12], 0)
	binary.LittleEndian.PutUint32(body[12:16], channelType)
	return body, nil
}
