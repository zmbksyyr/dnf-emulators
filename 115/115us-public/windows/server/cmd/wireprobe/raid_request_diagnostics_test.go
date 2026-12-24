package main

import (
	"bytes"
	"dfolan/internal/catalog"
	"dfolan/internal/game/wire"
	"testing"
)

func TestRaidUnhandledRequestUsesNativeBindingWithoutRaidFlag(t *testing.T) {
	var events []map[string]any
	client := &gameConnection{
		gatewayRuntime: &gatewayRuntime{
			channelDirectory: &catalog.ChannelDirectory{ByType: map[uint32]catalog.ChannelAttributes{112: {Town: 228}}},
			raidEntrances:    map[uint32]catalog.RaidEntrance{112: {Path: "native.ctp", MemberMax: 12, StartMinimum: 1, PartyMax: 3}},
		},
		channel:      7,
		channelTypes: map[uint32]uint32{7: 112},
		event:        func(event map[string]any) { events = append(events, event) },
	}
	request := &clientRequest{frame: wire.Frame{Type: 1, ID: 656}, verified: true, plaintext: bytes.Repeat([]byte{0x42}, 600)}
	client.logUnhandledRaidRequest(request)
	if len(events) != 1 || events[0]["entry_source"] != "native.ctp" || events[0]["command"] != "CREATE_RAID" || events[0]["bytes"] != 600 || len(events[0]["plain_hex"].(string)) != 1024 {
		t.Fatalf("source-bound raid request not recorded safely: %+v", events)
	}
	delete(client.raidEntrances, 112)
	client.logUnhandledRaidRequest(request)
	if len(events) != 1 {
		t.Fatal("ordinary channel request mislabelled as a raid")
	}
	client.channelDirectory.ByType[112] = catalog.ChannelAttributes{IsRaid: true}
	request.verified = false
	client.logUnhandledRaidRequest(request)
	request.verified = true
	request.frame.Type = 0
	client.logUnhandledRaidRequest(request)
	client.logUnhandledRaidRequest(nil)
	if len(events) != 1 {
		t.Fatal("unverified or non-command data logged as a raid request")
	}
	request.frame.Type = 1
	client.logUnhandledRaidRequest(request)
	if len(events) != 2 || events[1]["entry_bound"] != false {
		t.Fatal("flagged raid without imported rules lost diagnostic visibility")
	}
}

func TestRaidUnhandledRequestIsConnectedToDispatcher(t *testing.T) {
	client, conn, events := newDispatchTestClient()
	client.channel = 7
	client.channelTypes = map[uint32]uint32{7: 112}
	client.channelDirectory = &catalog.ChannelDirectory{ByType: map[uint32]catalog.ChannelAttributes{112: {Town: 228}}}
	client.raidEntrances = map[uint32]catalog.RaidEntrance{112: {Path: "native.ctp"}}
	// 660 REJOIN_RAID 仍无取证应答，保持诊断口径；656 现已由通用团本入口接管。
	request := &clientRequest{frame: wire.Frame{Type: 1, ID: 660}, verified: true, plaintext: []byte{0}}
	if got := client.dispatch(request); got != dispatchNext {
		t.Fatalf("diagnostic changed dispatch ownership: %v", got)
	}
	if len(*events) != 1 || (*events)[0]["kind"] != "raid_unhandled_request" || conn.Len() != 0 {
		t.Fatalf("missing diagnostic or speculative response: %+v bytes=%d", *events, conn.Len())
	}
	*events = nil
	fixture, err := wire.ServerFrame(0, 660, nil)
	if err != nil {
		t.Fatal(err)
	}
	client.responses = map[uint16][]byte{660: fixture}
	client.dispatch(request)
	for _, event := range *events {
		if event["kind"] == "raid_unhandled_request" {
			t.Fatal("answered request incorrectly reported as unhandled")
		}
	}
}
