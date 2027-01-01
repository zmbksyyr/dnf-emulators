package dnfbridge

import (
	"bytes"
	"context"
	"crypto/sha256"
	"fmt"
	"strconv"
	"time"

	"longheng.io/server/internal/modules/dnf/raid"
	"longheng.io/server/internal/modules/dnf/raidcurrency"
)

type currentAntonRewardCard struct {
	Card        byte
	Group       byte
	Plan        currentAntonRewardPlan
	Committed   bool
	CommittedAt time.Time
	Manual      bool
	// RefreshListTypes records the character containers written by the first
	// successful grant. RefreshRecorded distinguishes that authoritative empty
	// scope from an older card whose placements must be reconstructed.
	RefreshListTypes []byte
	RefreshRecorded  bool
	// GoldPlan / GoldCommitted 是金牌（客户端 Kind=0）冻结出的奖励计划与提交标记。
	// 仅当 (团本, 阶段, gold, 牌位) 配置池非空时启用；未配置 gold 槽时这两个字段
	// 保持零值，金牌走现有空显示分支（不发奖，行为不变）。
	GoldPlan      *currentAntonRewardPlan
	GoldCommitted bool
}

type currentAntonRewardPacket struct {
	opcode uint16
	class  byte
	body   []byte
}

func (s *Service) sendCurrentAntonRewardPackets(session *gameSession, state runtimeRaidState, packets []currentAntonRewardPacket, markScreen bool) error {
	if !s.currentRaidAuthenticated(session) {
		return raid.ErrRewardOwnership
	}
	o := &session.raidProjection
	o.mu.Lock()
	defer o.mu.Unlock()
	if o.failed {
		return fmt.Errorf("Anton reward transport previously failed")
	}
	latest, err := s.latestCurrentRaidProjectionState(session, state)
	if err != nil {
		return err
	}
	identity := currentRaidProjectionIdentity{InstanceID: latest.Battle.InstanceID, Phase: latest.Battle.Phase, CharID: session.selectedCharacterID, Generation: session.characterGeneration}
	if f := latest.Battle.RewardFlow[latest.Battle.Phase]; currentRaidOwnerRewardsCommitted(f, session.selectedCharacterID) &&
		(f.squadRequired() || o.rewardSquadDisplayIdentity == identity && !o.rewardSquadDisplayShownAt.IsZero()) {
		// A delayed click/movie packet must not reopen party masks over the
		// already committed squad/break screen. A final Anton kind0 reply is
		// different: it completes the already-owned party card with no gold
		// descriptors. The clock may settle the squad before that request arrives.
		var goldReply []byte
		if !markScreen {
			if card := f.Party[session.selectedCharacterID]; card != nil && card.Committed {
				if card.GoldCommitted && card.GoldPlan != nil {
					goldReply, err = raid.BuildRewardListBody(0, []raid.RewardDisplayCard{{CharacterID: session.selectedCharacterID, CardType: card.Card, Items: currentAntonPartyDisplayItems(*card.GoldPlan)}})
				} else {
					goldReply, err = raid.BuildRewardListBody(0, []raid.RewardDisplayCard{{CharacterID: session.selectedCharacterID, CardType: card.Card}})
				}
				if err != nil {
					return err
				}
			}
		}
		ownedGoldReply := func(packet currentAntonRewardPacket) bool {
			return len(goldReply) != 0 && packet.class == 0 && packet.opcode == 600 && bytes.Equal(packet.body, goldReply)
		}
		for _, packet := range packets {
			if packet.class != 1 && !ownedGoldReply(packet) {
				s.logCurrentRaidRewardWire(session, packet, latest.Battle.InstanceID, latest.Battle.Mode, latest.Battle.Phase, false, "squad_shown_at_filtered")
			}
		}
		filtered := packets[:0]
		for _, packet := range packets {
			if packet.class == 1 || ownedGoldReply(packet) {
				filtered = append(filtered, packet)
			}
		}
		packets = filtered
		markScreen = false
	}
	if markScreen && o.rewardScreenSent && o.rewardScreenIdentity == identity {
		packets = packets[:1]
	}
	for _, packet := range packets {
		if err := s.sendGameUpperRawClassCodec(session, packet.opcode, packet.body, packet.class, true); err != nil {
			s.logCurrentRaidRewardWire(session, packet, latest.Battle.InstanceID, latest.Battle.Mode, latest.Battle.Phase, false, "send_failed")
			o.failed = true
			if session.conn != nil {
				_ = session.conn.Close()
			}
			return err
		}
		s.logCurrentRaidRewardWire(session, packet, latest.Battle.InstanceID, latest.Battle.Mode, latest.Battle.Phase, true, "")
	}
	for _, packet := range packets {
		if packet.class == 0 && packet.opcode == 600 && len(packet.body) > 0 && packet.body[0] == 1 {
			s.raidMu.Lock()
			s.markCurrentAntonPartyShownLocked(latest.Battle.InstanceID, latest.Battle.Phase, time.Now())
			s.raidMu.Unlock()
			break
		}
	}
	if markScreen {
		o.rewardScreenIdentity, o.rewardScreenSent = identity, true
		// Only this connection's successfully opened party screen anchors its
		// choice window; another member's partial card reveal does not.
		for _, packet := range packets {
			if packet.class == 0 && packet.opcode == 600 && len(packet.body) > 0 && packet.body[0] == 1 {
				s.raidMu.Lock()
				s.markCurrentRaidPartySelectionShownLocked(identity.InstanceID, identity.Phase, identity.CharID, time.Now())
				s.raidMu.Unlock()
				break
			}
		}
	}
	if latest.Battle.Mode == 1 || latest.Battle.Mode == 3 || latest.Battle.Mode == 2 && !latest.Battle.Single {
		// Share successful manual party displays with the flow projection.
		// Gold masks must not replace the party display signature.
		for _, packet := range packets {
			if packet.class == 0 && packet.opcode == 600 && len(packet.body) > 0 && packet.body[0] == 1 {
				o.rewardDisplayIdentity = identity
				o.rewardDisplaySignature = sha256.Sum256(packet.body)
			}
		}
	}
	return nil
}

// A client cannot initiate reward selection until this connection received
// the authoritative result. Reconnection must restore that result first.
func currentAntonResultDelivered(session *gameSession, state runtimeRaidState) bool {
	if session == nil || state.Battle == nil {
		return false
	}
	o := &session.raidProjection
	o.mu.Lock()
	defer o.mu.Unlock()
	identity := currentRaidProjectionIdentity{InstanceID: state.Battle.InstanceID, Phase: state.Battle.Phase, CharID: session.selectedCharacterID, Generation: session.characterGeneration}
	return !o.failed && o.resultSent && o.resultIdentity == identity
}

func (s *Service) currentAntonRewardState(session *gameSession) (runtimeRaidState, error) {
	if !s.currentRaidAuthenticated(session) {
		return runtimeRaidState{}, raid.ErrRewardOwnership
	}
	s.raidMu.Lock()
	live := s.runtimeRaidByMemberLocked(session.selectedCharacterID)
	var state runtimeRaidState
	if live != nil {
		state = cloneRuntimeRaidState(*live)
	}
	committed := state.Battle != nil && ((!state.Battle.Single && state.Battle.Phase == 0) || s.currentAntonFinalWeeklyCommittedLocked(state))
	s.raidMu.Unlock()
	b := state.Battle
	if b == nil || !committed || b.ChannelID != session.channel.ID || b.ChannelType != session.channel.Type || b.MemberAccounts[session.selectedCharacterID] != s.accountIDForSession(session) || !currentAntonResultDelivered(session, state) {
		return runtimeRaidState{}, raid.ErrRewardOwnership
	}
	result, err := prepareCurrentAntonResultProjection(state, 0)
	if err != nil || result.Failed {
		return runtimeRaidState{}, raid.ErrRewardIneligible
	}
	return state, nil
}

func (s *Service) handleCurrentAntonMovieCompletion(session *gameSession, op uint16, body []byte) error {
	req, err := raid.DecodeMovieSkipRequest(body)
	if err != nil {
		return s.sendRaidCommandFailure(session, op)
	}
	if session != nil {
		session.raidProjection.mu.Lock()
		failed := session.raidProjection.failed
		session.raidProjection.mu.Unlock()
		if failed {
			return fmt.Errorf("raid movie transport previously failed")
		}
	}
	if session == nil || session.loginRevoked.Load() {
		return raid.ErrRewardOwnership
	}
	if !req.Completed {
		return s.sendCurrentRaidMovieSkipPrompt(session, op)
	}
	if handled, err := s.handleCurrentRaidFailureMovieCompletion(session, op); handled {
		return err
	}
	state, err := s.currentAntonRewardState(session)
	if err != nil {
		return s.sendRaidCommandFailure(session, op)
	}
	// Keep delivery and phase ownership together until the movie completion
	// is recorded. An old scene must not ready a newly selected character.
	o := &session.raidProjection
	o.mu.Lock()
	identity := currentRaidProjectionIdentity{InstanceID: state.Battle.InstanceID, Phase: state.Battle.Phase, CharID: session.selectedCharacterID, Generation: session.characterGeneration}
	s.raidMu.Lock()
	live := s.runtimeRaidByMemberLocked(identity.CharID)
	valid := !o.failed && o.resultSent && o.resultIdentity == identity && !session.loginRevoked.Load() &&
		s.boundGameSessionCharacterCurrent(boundGameSessionCharacter{session: session, character: identity.CharID, generation: identity.Generation}) &&
		live != nil && live.Started && live.RaidKey == state.RaidKey && live.Battle != nil && live.Battle.PhaseCompleted && !live.Battle.TimedOut &&
		live.Battle.InstanceID == identity.InstanceID && live.Battle.Phase == identity.Phase &&
		live.Battle.ChannelID == session.channel.ID && live.Battle.ChannelType == session.channel.Type &&
		live.Battle.MemberAccounts[identity.CharID] == s.accountIDForSession(session)
	if valid {
		if live.Battle.RewardCardReady[state.Battle.Phase] == nil {
			live.Battle.RewardCardReady[state.Battle.Phase] = map[uint16]bool{}
		}
		live.Battle.RewardCardReady[state.Battle.Phase][session.selectedCharacterID] = true
		o.movieIdentity = identity
		o.movieCompleted = true
	}
	s.raidMu.Unlock()
	o.mu.Unlock()
	if !valid {
		return s.sendRaidCommandFailure(session, op)
	}
	s.logInfo("dnfbridge raid movie stage", "kind", "game-raid-movie-stage", "char_id", session.selectedCharacterID, "instance_id", state.Battle.InstanceID, "mode", state.Battle.Mode, "phase", state.Battle.Phase, "stage", 1)
	if flow := state.Battle.RewardFlow[state.Battle.Phase]; currentRaidOwnerRewardsCommitted(flow, session.selectedCharacterID) && flow.squadRequired() {
		if err := s.sendCurrentAntonRewardPackets(session, state, []currentAntonRewardPacket{{opcode: op, class: 1, body: []byte{1}}}, false); err != nil {
			return err
		}
		return s.sendCurrentAntonRewardFlowProjection(session, state)
	}
	// Successful reward state4 has stateArgument0 in either phase. Argument1
	// is reserved for failure and must not be derived from the phase index.
	packets := []currentAntonRewardPacket{{opcode: op, class: 1, body: []byte{1}}, {opcode: 587, class: 0, body: []byte{4, 0}}}
	if currentAntonPhaseClearCount(state.Battle, session.selectedCharacterID) < state.Battle.AntonRewards.Phases[state.Battle.Phase].MinimumClears {
		return s.sendCurrentAntonRewardPackets(session, state, packets, true)
	}
	member := state.Members[runtimeRaidMemberIndex(state, session.selectedCharacterID)]
	peers := state.Members
	if flow := state.Battle.RewardFlow[state.Battle.Phase]; flow != nil {
		peers = nil
		found := false
		for _, owner := range flow.Recipients {
			if owner.CharacterID == member.CharID {
				member.GroupIndex, found = owner.Group, true
			}
			peers = append(peers, runtimeRaidMemberState{CharID: owner.CharacterID, GroupIndex: owner.Group})
		}
		if !found {
			return s.sendRaidCommandFailure(session, op)
		}
	}
	var cards []raid.RewardDisplayCard
	visible := s.currentRaidPartyRewardDisplayMembers(session, state)
	for _, peer := range peers {
		if visible[peer.CharID] && currentAntonPhaseClearCount(state.Battle, peer.CharID) >= state.Battle.AntonRewards.Phases[state.Battle.Phase].MinimumClears {
			card := raid.RewardDisplayCard{CharacterID: peer.CharID, CardType: byte(len(cards) + 1)}
			if selected := state.Battle.RewardCards[state.Battle.Phase][peer.CharID]; selected != nil && selected.Committed &&
				currentRaidPartyRewardRevealReady(state.Battle, state.Battle.RewardCards[state.Battle.Phase][session.selectedCharacterID]) {
				card.CardType = selected.Card
				card.Items = currentAntonPartyDisplayItems(selected.Plan)
			}
			cards = append(cards, card)
		}
	}
	if len(cards) == 0 || len(cards) > 4 {
		return fmt.Errorf("Anton reward party exceeds native four-card layout")
	}
	for _, kind := range []byte{1, 0} {
		projection := cards
		if kind == 0 {
			projection = append([]raid.RewardDisplayCard(nil), cards...)
			for i := range projection {
				projection[i].Items = nil
			}
		}
		body, err := raid.BuildRewardListBody(kind, projection)
		if err != nil {
			return err
		}
		packets = append(packets, currentAntonRewardPacket{opcode: 600, body: body})
	}
	return s.sendCurrentAntonRewardPackets(session, state, packets, true)
}

// The configured premium choice flag belongs in NOTI600's first descriptor
// byte: 0202FB56 stores it at ItemReward+44, and 0192B190 selects the premium
// opening in all three team-raid UIs only when it equals one. The last byte
// instead hides a limit-capped item (+41); actual granted contents keep it clear.
func currentAntonPartyDisplayItems(plan currentAntonRewardPlan) []raid.RewardDisplayItem {
	var items []raid.RewardDisplayItem
	for _, reward := range plan.Rewards {
		if reward.Definition.ItemID == raidcurrency.FateItemID && plan.FateGranted != nil {
			reward.Count = *plan.FateGranted
			if reward.Count == 0 {
				continue
			}
		}
		items = append(items, raid.RewardDisplayItem{ObjectKind: plan.Choice.Flags, ItemID: reward.Definition.ItemID, Quantity: uint16(reward.Count)})
	}
	return items
}

// Holds only raidMu while reserving the immutable card/plan; no DB/transport
// runs here. The existing domain asset owner serializes concurrent claims.
func (s *Service) freezeCurrentAntonPartyCard(session *gameSession, captured runtimeRaidState, requested byte, catalog *pvfDungeonDropCatalog, roll func(int64) (int64, error)) (currentAntonRewardCard, raid.RewardCommand, error) {
	if captured.Battle == nil || requested > 3 || !s.currentRaidAuthenticated(session) || !currentAntonResultDelivered(session, captured) {
		return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardOwnership
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	live := s.runtimeRaidByMemberLocked(session.selectedCharacterID)
	if live == nil || live.Battle == nil || live.Battle.InstanceID != captured.Battle.InstanceID || live.Battle.Phase != captured.Battle.Phase || live.Battle.MemberAccounts[session.selectedCharacterID] != s.accountIDForSession(session) {
		return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardOwnership
	}
	b := live.Battle
	if b.Phase > 1 || !b.RewardCardReady[b.Phase][session.selectedCharacterID] || requested > 3 {
		return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardIneligible
	}
	result, err := prepareCurrentAntonResultProjection(*live, 0)
	if err != nil || result.Failed || (result.FinalWeeklyRequired && !s.currentAntonFinalWeeklyCommittedLocked(*live)) {
		return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardIneligible
	}
	member := live.Members[runtimeRaidMemberIndex(*live, session.selectedCharacterID)]
	if flow := b.RewardFlow[b.Phase]; flow != nil {
		found := false
		for _, owner := range flow.Recipients {
			if owner.CharacterID == member.CharID {
				member.GroupIndex, found = owner.Group, true
				break
			}
		}
		if !found {
			return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardIneligible
		}
	}
	if member.GroupIndex < 1 || member.GroupIndex > currentRaidGroupMaximum(*live) {
		return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardIneligible
	}
	clears := currentAntonPhaseClearCount(b, member.CharID)
	minimum := b.AntonRewards.Phases[b.Phase].MinimumClears
	if clears < minimum {
		return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardIneligible
	}
	if b.RewardCards[b.Phase] == nil {
		b.RewardCards[b.Phase] = map[uint16]*currentAntonRewardCard{}
	}
	card := b.RewardCards[b.Phase][member.CharID]
	if card == nil {
		used := [4]bool{}
		for id, old := range b.RewardCards[b.Phase] {
			if old != nil && currentAntonRewardCardPeer(b.RewardFlow[b.Phase], member.CharID, id, old.Group, member.GroupIndex) && old.Card < 4 {
				used[old.Card] = true
			}
		}
		chosen := requested
		if used[chosen] {
			chosen = 4
			for i, taken := range used {
				if !taken {
					chosen = byte(i)
					break
				}
			}
		}
		if chosen > 3 {
			return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardIneligible
		}
		var plan currentAntonRewardPlan
		if len(b.GMRule.pool(b.Phase, 1)) > 0 {
			plan, err = b.GMRule.plan(catalog, b.Phase, 1, result.DomainRank, roll, b.PhaseCompletedAt)
			if err != nil {
				return currentAntonRewardCard{}, raid.RewardCommand{}, err
			}
		} else {
			var hotPlan currentAntonRewardPlan
			var hotOK bool
			if b.GMRule == nil {
				hotPlan, hotOK = resolveRaidRewardHotPlan(catalog, b.Mode, b.Phase, raidRewardKindNormal, chosen, raidRewardChoiceNormal, result.DomainRank, roll, b.PhaseCompletedAt)
			}
			if hotOK {
				plan = hotPlan
			} else {
				plan, err = resolveCurrentAntonRewardPlan(catalog, b.AntonRewards.Phases[b.Phase], "party_card", result.DomainRank, roll, b.PhaseCompletedAt)
				if err != nil {
					return currentAntonRewardCard{}, raid.RewardCommand{}, err
				}
			}
			plan, err = scaleRaidRewardPlan(plan)
			if err != nil {
				return currentAntonRewardCard{}, raid.RewardCommand{}, raid.ErrRewardReceipt
			}
			if plan.Choice.Flags != 0 {
				return currentAntonRewardCard{}, raid.RewardCommand{}, fmt.Errorf("unsupported nonordinary party-card descriptor")
			}
		}
		card = &currentAntonRewardCard{Card: chosen, Group: member.GroupIndex, Plan: plan}
		b.RewardCards[b.Phase][member.CharID] = card
	}
	copy := *card
	copy.Plan = cloneCurrentAntonRewardPlan(card.Plan)
	copy.RefreshListTypes = append([]byte(nil), card.RefreshListTypes...)
	command := raid.RewardCommand{AccountID: b.MemberAccounts[member.CharID], CharacterID: strconv.Itoa(int(member.CharID)), InstanceID: b.InstanceID, Mode: b.Mode, Phase: b.Phase, Kind: 1, Card: card.Card, MinimumClears: minimum, OwnedClears: clears, Fingerprint: card.Plan.Fingerprint, CompletedAt: b.PhaseCompletedAt}
	return copy, command, nil
}

func (s *Service) handleCurrentAntonRewardCard(session *gameSession, op uint16, body []byte) error {
	req, err := raid.DecodeRewardCardRequest(body)
	if err != nil {
		return s.sendRaidCommandFailure(session, op)
	}
	state, err := s.currentAntonRewardState(session)
	if err != nil {
		return s.sendRaidCommandFailure(session, op)
	}
	// No server PC-room membership is advertised/owned by this deployment.
	// The client flag alone cannot qualify an additional account asset grant.
	if req.Kind == 2 {
		return s.sendRaidCommandFailure(session, op)
	}
	if req.Kind == 0 {
		s.raidMu.Lock()
		live := s.runtimeRaidByMemberLocked(session.selectedCharacterID)
		var selected *currentAntonRewardCard
		goldReplay := false
		var minimumClears, ownedClears uint32
		var rank byte
		if live != nil && live.Battle != nil && live.Battle.InstanceID == state.Battle.InstanceID && live.Battle.Phase == state.Battle.Phase {
			old := live.Battle.RewardCards[state.Battle.Phase][session.selectedCharacterID]
			if old != nil && old.Committed {
				copy := *old
				selected = &copy
				goldReplay = old.GoldCommitted && old.GoldPlan != nil
				rank = byte(old.Plan.Choice.Rank)
				if flow := live.Battle.RewardFlow[state.Battle.Phase]; flow != nil {
					minimumClears = flow.Rewards.MinimumClears
					for _, owner := range flow.Recipients {
						if owner.CharacterID == session.selectedCharacterID {
							ownedClears = owner.Clears
							break
						}
					}
				}
			}
		}
		s.raidMu.Unlock()
		if selected == nil {
			return s.sendRaidCommandFailure(session, op)
		}
		// 金牌已冻结提交：回执幂等重放，只按既有计划重发展示，不再次发奖、不重抽。
		if goldReplay {
			display, err := raid.BuildRewardListBody(0, []raid.RewardDisplayCard{{CharacterID: session.selectedCharacterID, CardType: selected.Card, Items: currentAntonPartyDisplayItems(*selected.GoldPlan)}})
			if err != nil {
				return err
			}
			return s.sendCurrentAntonRewardPackets(session, state, []currentAntonRewardPacket{{opcode: 600, body: display}, {opcode: op, class: 1, body: []byte{1}}}, false)
		}
		catalog, err := s.currentAntonRewardDropCatalog()
		if err != nil {
			return s.sendRaidCommandFailure(session, op)
		}
		var goldPlan currentAntonRewardPlan
		var hotOK bool
		if state.Battle.GMRule == nil {
			goldPlan, hotOK = resolveRaidRewardHotPlan(catalog, state.Battle.Mode, state.Battle.Phase, raidRewardKindGold, selected.Card, raidRewardChoiceGold, rank, secureCurrentBoosterRoll, state.Battle.PhaseCompletedAt)
		}
		if !hotOK {
			// 未配置 gold 槽（缺失/禁用/空池/坏配置）：严格保留现有空显示分支，
			// 不发奖、不臆造物品，行为与改动前一致。
			display, err := raid.BuildRewardListBody(0, []raid.RewardDisplayCard{{CharacterID: session.selectedCharacterID, CardType: selected.Card}})
			if err != nil {
				return err
			}
			return s.sendCurrentAntonRewardPackets(session, state, []currentAntonRewardPacket{{opcode: 600, body: display}, {opcode: op, class: 1, body: []byte{1}}}, false)
		}
		goldPlan, err = scaleRaidRewardPlan(goldPlan)
		if err != nil {
			s.logGameEvent(session, "game-raid-gold-card-grant-deferred", "error", err)
			return s.sendRaidCommandFailure(session, op)
		}
		repositories, ok := s.repositoryGroup()
		if !ok {
			return s.sendRaidCommandFailure(session, op)
		}
		command := raid.RewardCommand{
			AccountID:     state.Battle.MemberAccounts[session.selectedCharacterID],
			CharacterID:   strconv.Itoa(int(session.selectedCharacterID)),
			InstanceID:    state.Battle.InstanceID,
			Mode:          state.Battle.Mode,
			Phase:         state.Battle.Phase,
			Kind:          raidRewardReceiptKindGold,
			Card:          selected.Card,
			MinimumClears: minimumClears,
			OwnedClears:   ownedClears,
			Fingerprint:   goldPlan.Fingerprint,
			CompletedAt:   state.Battle.PhaseCompletedAt,
		}
		ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
		result, err := grantCurrentAntonRewardPlan(ctx, repositories, catalog, goldPlan, command)
		cancel()
		if err != nil {
			s.logGameEvent(session, "game-raid-gold-card-grant-deferred", "error", err)
			return s.sendRaidCommandFailure(session, op)
		}
		goldCard := currentAntonRewardCard{Card: selected.Card, Plan: goldPlan}
		recordCurrentAntonRewardCardRefresh(&goldCard, result)
		// 首次冻结成功后把金牌计划挂回 live 卡；后续重复请求走上面的 goldReplay 分支。
		s.raidMu.Lock()
		live = s.runtimeRaidByMemberLocked(session.selectedCharacterID)
		if live != nil && live.Battle != nil && live.Battle.InstanceID == command.InstanceID && live.Battle.Phase == command.Phase {
			if stored := live.Battle.RewardCards[command.Phase][session.selectedCharacterID]; stored != nil && stored.Committed {
				cloned := cloneCurrentAntonRewardPlan(goldPlan)
				stored.GoldPlan = &cloned
				stored.GoldCommitted = true
				stored.RefreshListTypes = append([]byte(nil), goldCard.RefreshListTypes...)
			}
		}
		s.raidMu.Unlock()
		goldPlan.FateGranted = result.Plan.FateGranted
		display, err := raid.BuildRewardListBody(0, []raid.RewardDisplayCard{{CharacterID: session.selectedCharacterID, CardType: selected.Card, Items: currentAntonPartyDisplayItems(goldPlan)}})
		if err != nil {
			return err
		}
		if err := s.sendCurrentAntonRewardPackets(session, state, []currentAntonRewardPacket{{opcode: 600, body: display}, {opcode: op, class: 1, body: []byte{1}}}, false); err != nil {
			return err
		}
		if err := s.sendSelectedCurrentContainerListsRefresh(session, "raid_gold_card_after_commit"); err != nil {
			return err
		}
		if result.LedgerChanged || result.Replayed && currentAntonPlanContainsFate(goldPlan) {
			if err := s.refreshCurrentFateSnapshot(session); err != nil {
				return err
			}
		}
		if !currentRaidRewardVouchers(goldPlan).IsZero() {
			if err := s.sendCurrentAccountWallet(session); err != nil {
				return err
			}
		}
		s.notifyCurrentRaidRewardMailbox(session.selectedCharacterID, result.MailboxChanged)
		s.logGameEvent(session, "game-raid-gold-card-committed", "raid_key", state.RaidKey, "phase", command.Phase, "card", command.Card, "replayed", result.Replayed, "at", time.Now().Unix())
		return nil
	}
	catalog, err := s.currentAntonRewardDropCatalog()
	if err != nil {
		return s.sendRaidCommandFailure(session, op)
	}
	card, command, err := s.freezeCurrentAntonPartyCard(session, state, req.Card, catalog, secureCurrentBoosterRoll)
	if err != nil {
		return s.sendRaidCommandFailure(session, op)
	}
	repositories, ok := s.repositoryGroup()
	if !ok {
		return s.sendRaidCommandFailure(session, op)
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	result, err := grantCurrentAntonRewardPlan(ctx, repositories, catalog, card.Plan, command)
	cancel()
	if err != nil {
		s.logGameEvent(session, "game-raid-party-card-grant-deferred", "error", err)
		return s.sendRaidCommandFailure(session, op)
	}
	var revealState runtimeRaidState
	s.raidMu.Lock()
	live := s.runtimeRaidByMemberLocked(session.selectedCharacterID)
	if live != nil && live.Battle != nil && live.Battle.InstanceID == command.InstanceID && live.Battle.Phase == command.Phase {
		selected := live.Battle.RewardCards[command.Phase][session.selectedCharacterID]
		if selected != nil && selected.Plan.Fingerprint == command.Fingerprint && selected.Card == command.Card {
			markCurrentRaidCardCommitted(selected, time.Now(), true)
			selected.Plan.FateGranted = result.Plan.FateGranted
			if flow := live.Battle.RewardFlow[command.Phase]; flow != nil {
				flow.PartyManual = true
				markCurrentAntonPartyCommittedLocked(flow, time.Now())
				if live.Battle.Mode == 1 && !live.Battle.Single {
					revealState = cloneRuntimeRaidState(*live)
				}
			}
		}
	}
	s.raidMu.Unlock()
	card.Plan.FateGranted = result.Plan.FateGranted
	markCurrentRaidCardCommitted(&card, time.Now(), true)
	recordCurrentAntonRewardCardRefresh(&card, result)
	display, err := raid.BuildRewardListBody(1, []raid.RewardDisplayCard{{CharacterID: session.selectedCharacterID, CardType: card.Card, Items: currentAntonPartyDisplayItems(card.Plan)}})
	if err != nil {
		return err
	}
	// Keep the native one-owner reveal and ACK intact. Any already committed
	// peers are a separate incremental update, without a second screen-open.
	packets := []currentAntonRewardPacket{{opcode: 600, body: display}, {opcode: op, class: 1, body: []byte{1}}}
	if revealState.Battle != nil {
		visible := s.currentRaidPartyRewardDisplayMembers(session, revealState)
		flow := revealState.Battle.RewardFlow[command.Phase]
		var revealed []raid.RewardDisplayCard
		for _, recipient := range flow.Recipients {
			id := recipient.CharacterID
			if peer := flow.Party[id]; id != session.selectedCharacterID && visible[id] && peer != nil && peer.Committed {
				revealed = append(revealed, raid.RewardDisplayCard{CharacterID: id, CardType: peer.Card, Items: currentAntonPartyDisplayItems(peer.Plan)})
			}
		}
		if len(revealed) > 0 {
			update, err := raid.BuildRewardListBody(1, revealed)
			if err != nil {
				return err
			}
			packets = append(packets, currentAntonRewardPacket{opcode: 600, body: update})
		}
	}
	if err := s.sendCurrentAntonRewardPackets(session, state, packets, false); err != nil {
		return err
	}
	// Refresh from persisted assets, also on a replay after a prior lost write.
	if err := s.sendSelectedCurrentContainerListsRefresh(session, "raid_party_card_after_commit"); err != nil {
		return err
	}
	if result.LedgerChanged || result.Replayed && currentAntonPlanContainsFate(card.Plan) {
		if err := s.refreshCurrentFateSnapshot(session); err != nil {
			return err
		}
	}
	if !currentRaidRewardVouchers(card.Plan).IsZero() {
		if err := s.sendCurrentAccountWallet(session); err != nil {
			return err
		}
	}
	s.notifyCurrentRaidRewardMailbox(session.selectedCharacterID, result.MailboxChanged)
	// The periodic flow projects current-squad reveals to viewers whose movie
	// is finished. Their completion predicate remains tied to their own row.
	s.logGameEvent(session, "game-raid-party-card-committed", "raid_key", state.RaidKey, "phase", command.Phase, "card", card.Card, "replayed", result.Replayed, "at", time.Now().Unix())
	return s.sendCurrentLukeLocalPartyCompletion(session, state)
}
