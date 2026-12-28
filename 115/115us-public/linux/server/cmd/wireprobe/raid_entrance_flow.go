// [115US-NEW:raid-entrance] 二开新增（上游基线无此文件）
package main

// [115US-MOD:raid-entrance] 雾神之后的通用团本入口接线。
//
// 巴卡尔（频道 type 82）有自己的 bakal_flow.go 全流程；本文件接管其余
// PVF 已绑定入口的团本频道：雾隐之地（93）、人造神纳波尔（98/107）、
// 雾岚黄昏战（111）、狄瑞吉攻坚战（120）。112 未登记在原生频道表中，
// 由 delezieraid.normal.ctp 的 [CHANNEL TYPE] 显式绑定，按来源回落 kind 14。
//
// 证据分层：
//   - 字段偏移与应答串：交接包 raid_entrance.go（656/657/650/661/1353/2121）
//     与 internal/game/protocol/raid_entrance115.go 的既有编解码。
//   - 入口规则（成员上限/开战下限/待机区）：PVF 直读 catalog.RaidEntrance
//     （TestFourRaidEntrancesNativePVF / TestDelezieModeNativePVF）。
//   - 建团后的待机区落地串（N578→ACK656→NOTI23→NOTI24）：参考更新包 R7
//     的已验证顺序（开发资料/交付/merge-records/2026-10-18-R7参考更新包合并.md）。
//
// 开战按源决定：雾神(93)/纳波尔(98/107)/雾岚(111) 的源声明了战场房间与阶段
// 时钟，CMD2089 放行后由本文件下发 574/581、到点转 0200 并公布 N572 房间清单，
// 客户端随后自己点门口发 CMD2062 进战场（见 raidEntranceStart）。狄瑞吉的 CTP
// 源至今不声明房间清单，CMD658 现网零帧且无应答消费者，两者仍显式拒绝：拒绝落
// 事件、回原生失败帧，并用 NOTI488 文本弹窗说明边界，绝不吞帧或伪造开战。

import (
	"dfolan/internal/catalog"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/legion"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"sort"
	"time"
)

// raidEntranceCommands 是本接线接管的原生 raid 信封。659/660/662/882/883/
// 886/1361 仍只做诊断（raid_channels.go），它们的应答串尚未取证。
var raidEntranceCommands = map[uint16]string{
	650:  "RAID_ENTRY_COST_INFO",
	656:  "CREATE_RAID",
	657:  "LEAVE_RAID",
	658:  "START_RAID",
	661:  "RAID_MANAGER_WORK",
	1353: "REQUEST_RAID_INFO",
	2089: "START_RAID_VOTE",
	2121: "RAID_UPDATE_CONTROL",
}

// raidEntranceKind resolves the native raid kind this channel speaks.
// Channels absent from the native switch (112) are accepted only when the
// same PVF entry carries Delezie source rules, and then as kind 14. Kinds below
// 11 belong to legacy raids whose content is not shipped with this client;
// they keep their diagnostic-only behaviour.
func raidEntranceKind(channel uint32, entry catalog.RaidEntrance) (byte, bool) {
	if kind, ok := protocol.RaidKindForChannel(channel); ok && kind >= 11 {
		return kind, true
	}
	if entry.Delezie != nil {
		return 14, true
	}
	return 0, false
}

// dispatchRaidEntrance routes the generic raid envelope on PVF-bound channels.
// It sits right after dispatchBakal: the Bakal channel keeps its own flow and
// must never be intercepted here.
func (client *gameConnection) dispatchRaidEntrance(request *clientRequest) dispatchAction {
	if request.frame.Type != 1 || !client.bootstrapped || client.worldState == nil || !request.verified || client.gatewayRuntime == nil {
		return dispatchNext
	}
	if _, ok := raidEntranceCommands[request.frame.ID]; !ok {
		return dispatchNext
	}
	w := client.worldState
	if w.channelType == legion.BakalChannelType {
		return dispatchNext
	}
	entry, bound := client.raidEntrances[w.channelType]
	if !bound {
		return dispatchNext
	}
	kind, ok := raidEntranceKind(w.channelType, entry)
	if !ok {
		return dispatchNext
	}
	switch request.frame.ID {
	case 650:
		return client.raidEntranceEntryCost(request, entry)
	case 656:
		return client.raidEntranceCreate(request, entry, kind)
	case 657:
		return client.raidEntranceLeave(request, entry)
	case 658:
		return client.raidEntranceStartBlocked(request, entry, "CMD658 START_RAID has no native response consumer and no live request frame in the cloud corpus, so it stays refused")
	case 2089:
		return client.raidEntranceStart(request, entry)
	case 661:
		return client.raidEntranceAssign(request, entry)
	case 1353:
		return client.raidEntranceInfo(request, entry)
	case 2121:
		return client.raidEntranceControl(request, entry)
	}
	return dispatchNext
}

// refuseRaidEntrance records the native refusal and answers the failed native
// frame. No guessed success packet is ever sent.
func (client *gameConnection) refuseRaidEntrance(request *clientRequest, entry catalog.RaidEntrance, reason string) dispatchAction {
	w := client.worldState
	body := request.plaintext
	if len(body) > 512 {
		body = body[:512]
	}
	client.event(map[string]any{
		"kind": "raid_entry_refused", "id": request.frame.ID,
		"command":      raidEntranceCommands[request.frame.ID],
		"character_id": w.role.ID, "channel_type": w.channelType,
		"source": entry.Path, "bytes": len(request.plaintext),
		"plain_hex": hex.EncodeToString(body), "reason": reason,
	})
	if client.output.send(1, request.frame.ID, protocol.Refusal(19)) != nil {
		return dispatchClose
	}
	return dispatchHandled
}

func (client *gameConnection) raidEntranceCreate(request *clientRequest, entry catalog.RaidEntrance, kind byte) dispatchAction {
	w := client.worldState
	req, err := protocol.DecodeRaidCreateRequest(request.plaintext)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if req.Kind != kind {
		return client.refuseRaidEntrance(request, entry, fmt.Sprintf("raid kind %d does not match channel %d native kind %d", req.Kind, w.channelType, kind))
	}
	if entry.MemberMax == 0 || entry.Waiting.AreaID == 0 || entry.Waiting.AreaID > 65535 {
		return client.refuseRaidEntrance(request, entry, "PVF raid waiting room is incomplete")
	}
	if w.raidRecruitment != nil {
		return client.refuseRaidEntrance(request, entry, "connection already owns a raid waiting room")
	}
	if w.activeDungeon != nil || w.selectingDungeon {
		return client.refuseRaidEntrance(request, entry, "character is not available in town")
	}
	if w.role.ID <= 0 || w.role.WireID == 0 || w.role.WireID == 65535 {
		return client.refuseRaidEntrance(request, entry, "character is not available in town")
	}
	if entry.Waiting.MinimumLevel > 0 && uint32(w.level) < entry.Waiting.MinimumLevel {
		return client.refuseRaidEntrance(request, entry, "waiting-room level requirement")
	}
	var delezieMode *catalog.DelezieModeRules
	if kind == 14 {
		// The current PVF decides which modes this channel exposes. Never
		// substitute normal rules for an unavailable single/match/hard mode.
		delezieMode, err = delezieModeForTeam(entry, w.channelType, req)
		if err != nil {
			return client.refuseRaidEntrance(request, entry, err.Error())
		}
	}
	var state character.State
	if err = json.Unmarshal(w.role.State, &state); err != nil {
		return client.refuseRaidEntrance(request, entry, "invalid saved character state")
	}
	// The leader record carries the packed growtype/stage byte read by the
	// current client (14563eee3: low nibble advancement, bits4..6 awakening).
	advance, err := state.WireAdvancement()
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	teamID, err := protocol.RaidTeamID(w.serverID, w.channelType, client.raidTeamSequence.Add(1))
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	var fame uint32
	if w.characters != nil && w.characters.Equipment != nil {
		fame, err = w.characters.EquipmentFame(w.role.State)
		if err != nil {
			return client.refuseRaidEntrance(request, entry, err.Error())
		}
	}
	// MemberArea is the source waiting-room AREA (never the town id): the
	// native start predicate compares it with the raid script's waiting room.
	recruitment := protocol.RaidRecruitment{ID: teamID, Create: req, Leader: w.role.WireID, LeaderName: w.role.Name, LeaderProfession: w.role.Profession, LeaderAdvancement: advance, LeaderLevel: w.level, MemberCount: 1, MemberPosition: 0, MemberArea: uint16(entry.Waiting.AreaID), MemberMax: entry.MemberMax, LeaderFame: fame}
	details, err := protocol.RaidOwnedDetails(recruitment)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if err = client.output.send(0, 578, details); err != nil {
		return dispatchClose
	}
	if err = client.output.send(1, 656, protocol.RaidCreateSuccess(teamID)); err != nil {
		return dispatchClose
	}
	origin := w.state.Position
	w.raidRecruitment, w.raidOrigin = &recruitment, origin
	x, y := entry.Waiting.Spawn()
	w.state.Position = database.WorldPosition{Town: entry.Waiting.TownID, Area: entry.Waiting.AreaID, X: x, Y: y}
	w.raidWaiting = true
	// Waiting-room position is session-local: it is never written through
	// SaveWorld, so the normal town row of the character stays untouched.
	area, err := w.userAreaPayload()
	if err != nil {
		return dispatchClose
	}
	if err = client.output.send(0, 23, area); err != nil {
		return dispatchClose
	}
	w.enterArea()
	if err = w.introducePeers(client.output.send); err != nil {
		return dispatchClose
	}
	scene, err := w.areaPayload()
	if err != nil {
		return dispatchClose
	}
	if err = client.output.send(0, 24, scene); err != nil {
		return dispatchClose
	}
	created := map[string]any{"kind": "raid_created_waiting", "raid_id": teamID, "character_id": w.role.ID, "channel_type": w.channelType, "source": entry.Path, "town": w.state.Position.Town, "area": w.state.Position.Area, "member_max": entry.MemberMax, "start_minimum": entry.StartMinimum}
	if delezieMode != nil {
		created["difficulty"] = delezieMode.Difficulty.Name()
	}
	client.event(created)
	return dispatchHandled
}

func (client *gameConnection) raidEntranceLeave(request *clientRequest, entry catalog.RaidEntrance) dispatchAction {
	w := client.worldState
	if _, err := protocol.DecodeRaidLeaveRequest(request.plaintext); err != nil {
		return client.refuseRaidEntrance(request, entry, fmt.Sprintf("invalid leave raid body: %d", len(request.plaintext)))
	}
	if w.raidRecruitment == nil {
		return client.refuseRaidEntrance(request, entry, "no owned raid")
	}
	// Leaving mid-battle would move the session out from under an open dungeon.
	if w.activeDungeon != nil {
		return client.refuseRaidEntrance(request, entry, "finish the battle room before leaving the raid")
	}
	raidID := w.raidRecruitment.ID
	// 144cda220 reads an additional u8 on success (zero = normal leave).
	if err := client.output.send(1, 657, protocol.RaidLeaveSuccess()); err != nil {
		return dispatchClose
	}
	w.raidRecruitment, w.raidWaiting, w.raidRun = nil, false, nil
	w.raidEntry, w.raidMode, w.raidSettled = nil, "", false
	w.state.Position = w.raidOrigin
	area, err := w.userAreaPayload()
	if err != nil {
		return dispatchClose
	}
	if err = client.output.send(0, 23, area); err != nil {
		return dispatchClose
	}
	w.enterArea()
	if err = w.introducePeers(client.output.send); err != nil {
		return dispatchClose
	}
	scene, err := w.areaPayload()
	if err != nil {
		return dispatchClose
	}
	if err = client.output.send(0, 24, scene); err != nil {
		return dispatchClose
	}
	if list, err := protocol.RaidRecruitmentList(nil); err == nil {
		if err = client.output.send(0, 577, list); err != nil {
			return dispatchClose
		}
	}
	client.event(map[string]any{"kind": "raid_left_waiting", "raid_id": raidID, "character_id": w.role.ID, "channel_type": w.channelType, "town": w.state.Position.Town, "area": w.state.Position.Area})
	return dispatchHandled
}

func (client *gameConnection) raidEntranceAssign(request *clientRequest, entry catalog.RaidEntrance) dispatchAction {
	w := client.worldState
	action, actor, value, err := protocol.DecodeRaidAssignment(request.plaintext)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if w.raidRecruitment == nil || !w.raidWaiting {
		return client.refuseRaidEntrance(request, entry, "not in an owned raid waiting room")
	}
	if actor != w.role.WireID {
		return client.refuseRaidEntrance(request, entry, "raid assignment actor is not the owning leader")
	}
	if action == protocol.RaidManagerFormationSlot {
		return client.raidEntranceFormationSlot(request, entry, actor, value)
	}
	if value > entry.MemberMax || value > 255 {
		return client.refuseRaidEntrance(request, entry, "raid assignment outside source formation")
	}
	next := *w.raidRecruitment
	next.MemberPosition = byte(value)
	body, err := protocol.RaidAssignmentUpdate(next)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if err = client.output.send(0, 578, body); err != nil {
		return dispatchClose
	}
	if err = client.output.send(1, 661, protocol.RaidAssignmentSuccess()); err != nil {
		return dispatchClose
	}
	*w.raidRecruitment = next
	client.event(map[string]any{"kind": "raid_member_assigned", "raid_id": next.ID, "actor": actor, "position": value, "character_id": w.role.ID})
	return dispatchHandled
}

// raidEntranceFormationSlot answers the 攻坚队 队伍编制 window (CMD661 action 2).
//
// The native send sites 0x144311CC0 / 0x1443128C0 / 0x1407048B0 write
// action, member wire id and the slot 10*group+1+index (group 0..2, index 0..3,
// so the twelve slots of a 12-man raid). The client's own answer consumer is
// 0x144CDA490, registered for id 0x295 through the raid-scope command-result
// registrar 0x14599D4D0 at 0x144CD6515: it reads no body byte at all and only
// tests the success flag, so an accepted request is answered with the native
// success frame and nothing else. Refusing it instead is what made 雾岚防御战
// report 不能编队 — the player pressed 红队/黄队 and the gateway answered the
// generic failure, which the raid window shows as no reaction.
//
// The slot is the client's own formation choice; the gateway records it and
// does not invent an N578 field for it, because the leader record layout has no
// proven group column (the N578 reader 0x144CE30B0 feeds the same sender, so
// echoing a guessed column would be written back to the client as data).
//
// The slot is only checked against the native family, never against the
// source's member or party limits: 雾岚 declares [RAID MEMBER MAX] 8 and
// [RAID PARTY MAX] 1 yet its live client sends both slot 11 and slot 21, so no
// proven rule maps a group number onto those declarations.
func (client *gameConnection) raidEntranceFormationSlot(request *clientRequest, entry catalog.RaidEntrance, actor uint16, slot uint32) dispatchAction {
	w := client.worldState
	group, index, ok := protocol.RaidFormationSlotGroup(slot)
	if !ok {
		return client.refuseRaidEntrance(request, entry, fmt.Sprintf("raid formation slot %d is outside the native 10*group+1+index family", slot))
	}
	if err := client.output.send(1, 661, protocol.RaidAssignmentSuccess()); err != nil {
		return dispatchClose
	}
	client.event(map[string]any{"kind": "raid_formation_slot_assigned", "raid_id": w.raidRecruitment.ID, "actor": actor, "slot": slot, "group": group, "index": index, "character_id": w.role.ID, "channel_type": w.channelType, "reason": "formation choice recorded; the native answer consumer reads no body"})
	return dispatchHandled
}

func (client *gameConnection) raidEntranceInfo(request *clientRequest, entry catalog.RaidEntrance) dispatchAction {
	w := client.worldState
	mode, id, err := protocol.DecodeRaidInfoRequest(request.plaintext)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if w.raidRecruitment == nil || id != w.raidRecruitment.ID || (mode != 1 && mode != 2) {
		return client.refuseRaidEntrance(request, entry, "no owned native raid details")
	}
	var body []byte
	if mode == 1 {
		body, err = protocol.RaidMemberInfoSuccess(*w.raidRecruitment)
	} else {
		body, err = protocol.RaidFullInfoSuccess(*w.raidRecruitment)
	}
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if err = client.output.send(1, 1353, body); err != nil {
		return dispatchClose
	}
	// POST_CHARAC_INFO reader 146d5a3c0 consumes one byte and stamps the raid
	// manager. Without it the menu stays in its loading guard (R7 handover).
	if err = client.output.send(0, 1220, []byte{0}); err != nil {
		return dispatchClose
	}
	client.event(map[string]any{"kind": "raid_owned_details_sent", "id": 1353, "raid_id": id, "actor": w.role.WireID, "members": 1, "position": w.raidRecruitment.MemberPosition, "mode": mode, "plain_bytes": len(body)})
	return dispatchHandled
}

func (client *gameConnection) raidEntranceEntryCost(request *clientRequest, entry catalog.RaidEntrance) dispatchAction {
	if _, err := protocol.DecodeRaidUpdateControl(request.plaintext); err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	// CMD650 is entry-cost information. Native NOTI585 clears both pending
	// flags; no cost records are advertised until the source cost projection
	// exists. An empty vector is valid and omitting it leaves the UI locked.
	if err := client.output.send(0, 585, protocol.RaidEmptyEntryCostInfo()); err != nil {
		return dispatchClose
	}
	if err := client.output.send(1, 650, []byte{1}); err != nil {
		return dispatchClose
	}
	client.event(map[string]any{"kind": "raid_entry_cost_info_sent", "records": 0, "id": 650, "character_id": client.worldState.role.ID})
	return dispatchHandled
}

func (client *gameConnection) raidEntranceControl(request *clientRequest, entry catalog.RaidEntrance) dispatchAction {
	if _, err := protocol.DecodeRaidUpdateControl(request.plaintext); err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if err := client.output.send(1, 2121, []byte{1}); err != nil {
		return dispatchClose
	}
	return dispatchHandled
}

// raidTeamPlan resolves the battle rooms and clock this 攻坚队 created.
//
// The difficulty byte lives at Options[4] of the native create request; the
// 狄瑞吉 flow already reads it there (DelezieMode115). The mode names it yields
// (normal/hard/single/match) are the very keys the generic raid sources declare
// in their reward tree, so one enum serves every channel. A mode the entrance
// does not declare — or a source that declares no battle rooms at all, which is
// 狄瑞吉 today — returns false and the start stays refused.
func raidTeamPlan(entry catalog.RaidEntrance, create protocol.RaidCreateRequest) (catalog.SourceRoomPlan, string, bool) {
	mode := catalog.DelezieDifficulty(create.Options[4]).Name()
	if mode == "" {
		return catalog.SourceRoomPlan{}, "", false
	}
	plan, ok := entry.SourceRoomPlan(mode)
	return plan, mode, ok && len(plan.Rooms) > 0
}

// raidEntranceStart admits START_RAID_VOTE for a raid whose source declares its
// battle rooms. The captured 巴卡尔 run answers 2089 with a one-byte success and
// publishes NOTI574=0100 plus the bodyless NOTI581 first, so that order is kept;
// the run then activates after the source's own [START DELAY TIME].
func (client *gameConnection) raidEntranceStart(request *clientRequest, entry catalog.RaidEntrance) dispatchAction {
	w := client.worldState
	if w.raidRecruitment == nil || !w.raidWaiting {
		return client.refuseRaidEntrance(request, entry, "no owned raid waiting room")
	}
	if _, err := protocol.DecodeRaidStartVote(request.plaintext); err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	if w.raidRun != nil {
		return client.refuseRaidEntrance(request, entry, "this raid already opened its battle rooms")
	}
	plan, mode, ok := raidTeamPlan(entry, w.raidRecruitment.Create)
	if !ok {
		return client.raidEntranceStartBlocked(request, entry, fmt.Sprintf("mode %s declares no battle rooms, so the opening has nothing to publish", mode))
	}
	now := time.Now()
	run, err := legion.NewRaidRun(plan.Rooms, plan.Timeout, plan.MinimumClear, time.Duration(plan.StartDelay)*time.Second, now)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	// N574 and the owned N578 descriptor are separate native caches. A
	// state-only start left the latter idle (0/ff/0), so the attack-team UI
	// and automatic subparty creation continued to see an unopened raid.
	next := *w.raidRecruitment
	// The observed failing run was hard Asrahan: its own FLOOR=1 event
	// immediately opens five boss doors, unlike normal's buff-choice gate.
	// Never advertise every later-floor room as an initial hard-mode door.
	if entry.Asrahan != nil && mode == "hard" {
		initial, e := entry.Asrahan.OpeningPlan(true)
		if e != nil {
			return client.raidEntranceStartBlocked(request, entry, e.Error())
		}
		ids := make([]uint32, 0, len(initial.Symbols))
		for id := range initial.Symbols {
			ids = append(ids, id)
		}
		sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
		var initialization []legion.RaidFrame
		for _, id := range ids {
			initialization = append(initialization, legion.RaidFrame{Name: "asrahan_initial_symbol", ID: 570, Body: legion.BakalSourceSymbolFrame(id, initial.Symbols[id])})
		}
		if len(initial.OpenRooms) == 0 {
			return client.raidEntranceStartBlocked(request, entry, "hard Asrahan declares no initial doors")
		}
		initialization = append(initialization, legion.RaidFrame{Name: "asrahan_initial_doors", ID: 572, Body: legion.BakalOpenDungeonsFrame(initial.OpenRooms)})
		if e = run.ConfigureOpening(initialization); e != nil {
			return client.refuseRaidEntrance(request, entry, e.Error())
		}
		client.event(map[string]any{"kind": "asrahan_opening_source_bound", "symbols": len(initial.Symbols), "rooms": initial.OpenRooms, "deferred_effects": initial.DeferredEffects})
	}
	next.State = 1
	owned, err := protocol.RaidOwnedDetails(next)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	binary.LittleEndian.PutUint32(owned[4:], 2)
	vote, err := protocol.RaidSoloStartVote(next.Leader, 0)
	if err != nil {
		return client.refuseRaidEntrance(request, entry, err.Error())
	}
	opening := run.Start()
	packets := []outboundPacket{
		{"raid_start_vote", 0, 2343, vote},
		{opening[0].Name, 0, opening[0].ID, opening[0].Body},
		{"raid_lifecycle_preparing", 0, 578, owned},
		{opening[1].Name, 0, opening[1].ID, opening[1].Body},
	}
	if err = client.sendPlan(packets, client.logWorldResponseBody); err != nil {
		return dispatchClose
	}
	*w.raidRecruitment = next
	if err = client.output.send(1, 2089, legion.BakalAck()); err != nil {
		return dispatchClose
	}
	// The settlement reads the reward tree through this same entrance/mode pair,
	// so the difficulty byte is interpreted exactly once, at 开战.
	w.raidEntry = &entry
	w.raidMode = mode
	w.raidSettled = false
	w.raidRun = run
	client.event(map[string]any{
		"kind": "raid_start_allowed", "id": 2089, "raid_id": w.raidRecruitment.ID,
		"character_id": w.role.ID, "channel_type": w.channelType, "source": plan.EntrancePath,
		"mode": mode, "phase_tag": plan.PhaseTag, "rooms": plan.Rooms, "room_count": len(plan.Rooms),
		"timeout": plan.Timeout, "start_delay": plan.StartDelay, "minimum_clear": plan.MinimumClear,
		"reason": "battle rooms and clock taken from the raid source; mechanics are not simulated yet",
	})
	return dispatchHandled
}

// raidEntranceStartBlocked keeps start explicit when the source cannot describe
// the opening: refusing with a precise event beats swallowing the request (the
// old behaviour the players saw as "no response") and never fakes a start the
// server cannot run.
func (client *gameConnection) raidEntranceStartBlocked(request *clientRequest, entry catalog.RaidEntrance, boundary string) dispatchAction {
	w := client.worldState
	if w.raidRecruitment == nil || !w.raidWaiting {
		return client.refuseRaidEntrance(request, entry, "no owned raid waiting room")
	}
	if request.frame.ID == 2089 {
		if _, err := protocol.DecodeRaidStartVote(request.plaintext); err != nil {
			return client.refuseRaidEntrance(request, entry, err.Error())
		}
	}
	reason := fmt.Sprintf("raid channel %d has native entry source %s; %s", w.channelType, entry.Path, boundary)
	client.event(map[string]any{"kind": "raid_start_blocked", "id": request.frame.ID, "command": raidEntranceCommands[request.frame.ID], "raid_id": w.raidRecruitment.ID, "character_id": w.role.ID, "channel_type": w.channelType, "source": entry.Path, "reason": reason})
	action := client.refuseRaidEntrance(request, entry, reason)
	// The generic refusal code is silent in the raid UI. The native text
	// dialog (NOTI488/UI2875) states the boundary, mirroring the ticket
	// shortage flow: refusal first, readable reason second.
	if action == dispatchHandled {
		if body, err := protocol.TextDialogNotice(raidStartBlockedNotice(w.channelType)); err == nil {
			if client.output.send(0, 488, body) != nil {
				return dispatchClose
			}
		}
	}
	return action
}

// raidStartBlockedNotice names the native raid of the current channel so the
// dialog is understandable in-game; unknown channels keep a generic text.
func raidStartBlockedNotice(channel uint32) string {
	name := "该团本"
	switch channel {
	case 93:
		name = "雾神"
	case 98, 107:
		name = "人造神纳波尔"
	case 111:
		name = "雾岚黄昏战"
	case 112, 120:
		name = "狄瑞吉"
	}
	return name + "：开战流程暂未接通，无法开始攻坚；建团、待机区与详情查询可正常使用。"
}

// tickRaidRun drives the opening clock of an admitted raid from the connection's
// one-second ticker, the same way tickBakalOpening drives 巴卡尔: the run turns
// NOTI574 to 0200 and publishes its N572 room list after the source's start
// delay, then keeps NOTI584 alive on the captured ten-second cadence.
func (client *gameConnection) tickRaidRun(now time.Time) error {
	w := client.worldState
	if w == nil || w.raidRun == nil {
		return nil
	}
	frames := w.raidRun.Tick(now)
	w.raidDrainSettlementEvents(client.event)
	if len(frames) == 0 {
		return nil
	}
	packets := make([]outboundPacket, 0, len(frames))
	var lifecycle *outboundPacket
	if w.raidRecruitment != nil && w.raidRun.Stage() == legion.RaidRunActive && w.raidRecruitment.State != 2 {
		next := *w.raidRecruitment
		next.State = 2
		next.ActiveStartedAt = uint32(w.raidRun.ActiveSince().Unix())
		body, err := protocol.RaidOwnedDetails(next)
		if err != nil {
			return err
		}
		binary.LittleEndian.PutUint32(body[4:], 2)
		lifecycle = &outboundPacket{"raid_lifecycle_active", 0, 578, body}
		*w.raidRecruitment = next
	}
	for _, frame := range frames {
		packets = append(packets, outboundPacket{frame.Name, 0, frame.ID, frame.Body})
		if lifecycle != nil && frame.ID == legion.NotiBakalRaidState {
			packets = append(packets, *lifecycle)
			lifecycle = nil
		}
	}
	if lifecycle != nil {
		packets = append(packets, *lifecycle)
	}
	if w.raidRecruitment != nil {
		client.event(map[string]any{"kind": "raid_run_tick", "raid_id": w.raidRecruitment.ID, "character_id": w.role.ID, "channel_type": w.channelType, "active": w.raidRun.Stage() == legion.RaidRunActive, "frames": len(frames)})
	}
	return client.sendPlan(packets, client.logWorldResponseBody)
}

// authorizeRaidArea keeps an owned waiting room session-bound: only CMD657
// (leave raid) takes the player back to the pre-create position. Entering the
// waiting area is not gated — the channel town itself is the creation entrance.
//
// Moves inside the raid town are NOT refused here. The INS 战况图 is a separate
// area of the same town, and the source declares the edge between them: the
// PVF waiting rooms 186/2, 205/2, 225/2 and 228/2 each carry a portal to their
// own area 1, which is where the battle-room doors live. Refusing every area
// change made the 攻坚队 unable to open its 战况图 after 开战 ("按ins打不开战况图，
// 无法进图"), while the one raid that works on live — 巴卡尔 — lets its leader
// walk 152/1..152/4 freely because it never sets raidWaiting. Same-town moves
// therefore fall through to the ordinary portal gate, which still has to
// authorize the edge from the source; leaving the town still needs CMD657.
func (w *worldSession) authorizeRaidArea(r protocol.AreaChangeRequest) error {
	if !w.raidWaiting || w.raidRecruitment == nil {
		return nil
	}
	if r.Town == w.state.Position.Town {
		return nil
	}
	return fmt.Errorf("leave the owned raid before leaving its waiting room")
}
