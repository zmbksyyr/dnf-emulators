package dnfbridge

import (
	"bytes"
	"context"
	"strconv"
	"time"

	"golang.org/x/text/encoding/simplifiedchinese"
	"longheng.io/server/internal/platform/eventloop"
)

const currentPartyChatType byte = 2

// V179 NOTI65 names the sender without requiring a scene actor. Unlike guild
// type 6, ordinary party type 2 has no two decoration bytes after the result.
func buildCurrentPartyChatBody(channel byte, name, message []byte) []byte {
	var w packetWriter
	w.writeBytes([]byte{currentPartyChatType, 0})
	w.writeRawDstr(name)
	w.writeByte(channel)
	w.writeRawDstr(message)
	w.writeRawDstr(nil)
	return w.bytes()
}

func currentPartyChatName(name string) ([]byte, bool) {
	encoded, err := simplifiedchinese.GB18030.NewEncoder().Bytes([]byte(name))
	return encoded, err == nil && len(encoded) > 0 && len(encoded) <= rosterNameMaxBytes && bytes.IndexByte(encoded, 0) < 0
}

// currentGroupChatRequestDiagnostics returns the raw request shape so every
// silent rejection branch can be identified from logs alone. The hint u32 and
// trailing byte are never identity evidence: they are logged, not trusted.
func currentGroupChatRequestDiagnostics(request currentPeerChatRequest) []any {
	return []any{
		"message_type", request.MessageType,
		"target_id", request.TargetID,
		"unknown", request.Unknown,
		"has_trailing", request.HasTrailingValue,
		"trailing_value", request.TrailingValue,
		"target_name_len", len(request.TargetName),
		"message_len", len(request.Message),
		"body_len", request.BodyLen,
	}
}

func (s *Service) handleCurrentPartyChat(session *gameSession, op uint16, request currentPeerChatRequest) error {
	ctx, cancel := guildChatContext(session)
	defer cancel()
	reject := func(reason string) error {
		fields := append([]any{"reason", reason}, currentGroupChatRequestDiagnostics(request)...)
		s.logGameEvent(session, "game-party-chat-request-rejected", fields...)
		return s.sendCurrentGuildChatFrame(ctx, session, op, []byte{0, 1}, 1)
	}
	// 队伍频道由服务端 RuntimePartyManager 决定身份与收件人：请求里的 u16 提示、
	// 非 0 的未知 u32、尾字节和名字都不是鉴权凭据。当前客户端在本频道可能携带
	// 这些形态，一律只记录不拒绝；消息内容/长度与队员资格仍严格校验。
	if request.MessageType != currentPartyChatType || len(request.Message) == 0 || len(request.Message) > 255 ||
		bytes.IndexByte(request.Message, 0) >= 0 || len(request.TargetName) != 0 {
		return reject("invalid_request")
	}
	if request.Unknown != 0 || request.HasTrailingValue {
		fields := append([]any{"result", "accepted_with_client_hint"}, currentGroupChatRequestDiagnostics(request)...)
		s.logGameEvent(session, "game-party-chat-request-hint", fields...)
	}
	identity, bound := s.boundGameSessionCharacterSnapshot(session)
	if !bound {
		return reject("sender_binding")
	}
	account := s.accountIDForSession(session)
	reservation, err := s.reserveCurrentCharacterAssets(ctx, identity, account)
	if err != nil {
		return reject("sender_reservation")
	}
	defer s.releaseCurrentCharacterAssets(reservation)
	repos, available := s.repositoryGroup()
	if !available || repos.Character == nil {
		return reject("repository_unavailable")
	}
	actor, found, err := repos.Character.Load(ctx, strconv.Itoa(int(identity.character)))
	if err != nil || !found || account == "" || actor.AccountID != account {
		return reject("sender_ownership")
	}
	manager := s.runtimePartyManagerForService()
	state, found := manager.SnapshotByUser(identity.character, identity.generation)
	if !found || len(state.Members) < 2 {
		return reject("party_snapshot")
	}
	name, validName := currentPartyChatName(actor.Name)
	channel, validChannel := currentSessionOwnerChannelField(session)
	if !validChannel || !validName {
		return reject("sender_display")
	}
	validate := func() error {
		current, belongs := manager.SnapshotByUser(identity.character, identity.generation)
		if !belongs || current.ID != state.ID || len(current.Members) < 2 || !s.boundGameSessionCharacterCurrent(identity) {
			return errInvalidGameSessionEvent
		}
		return nil
	}
	if err := s.sendCurrentGuildChatFrameChecked(ctx, session, op, []byte{1}, 1, validate); err != nil {
		return err
	}
	body := buildCurrentPartyChatBody(channel, name, request.Message)
	if err := s.sendCurrentGuildChatFrameChecked(ctx, session, currentOfficialWhisperNotifyOpcode, body, 0, validate); err != nil {
		return err
	}
	s.releaseCurrentCharacterAssets(reservation)
	for _, member := range state.Members {
		if member.UserID == identity.character {
			continue
		}
		peer, online := s.onlineGameSessionCharacterSnapshot(member.UserID)
		if !online || peer.session.channel.ID != session.channel.ID {
			continue
		}
		current, belongs := manager.SnapshotByUser(peer.character, peer.generation)
		if !belongs || current.ID != state.ID || len(current.Members) < 2 {
			continue
		}
		if err := s.queueCurrentPartyChat(peer, state.ID, body); err != nil {
			s.logWarn("dnfbridge party chat recipient unavailable", "party_id", state.ID, "target_char_id", member.UserID, "error", err)
		}
	}
	s.logGameEvent(session, "game-party-chat-forwarded", "party_id", state.ID, "source_char_id", identity.character,
		"message_len", len(request.Message), "recipient_candidates", len(state.Members))
	return nil
}

func (s *Service) queueCurrentPartyChat(peer boundGameSessionCharacter, partyID uint16, body []byte) error {
	p := peer.session
	if p == nil || p.loginRevoked.Load() {
		return errInvalidGameSessionEvent
	}
	body = append([]byte(nil), body...)
	expires := time.Now().Add(createWriteTimeout)
	account := s.accountIDForSession(p)
	run := func() error {
		ctx, cancel := guildChatContext(p)
		defer cancel()
		ctx, expireCancel := context.WithDeadline(ctx, expires)
		defer expireCancel()
		reservation, err := s.reserveCurrentCharacterAssets(ctx, peer, account)
		if err != nil {
			return nil
		}
		defer s.releaseCurrentCharacterAssets(reservation)
		validate := func() error {
			current, belongs := s.runtimePartyManagerForService().SnapshotByUser(peer.character, peer.generation)
			if !belongs || current.ID != partyID || len(current.Members) < 2 || !s.boundGameSessionCharacterCurrent(peer) {
				return errInvalidGameSessionEvent
			}
			repos, available := s.repositoryGroup()
			if !available || repos.Character == nil || account == "" {
				return errInvalidGameSessionEvent
			}
			actor, found, err := repos.Character.Load(ctx, strconv.Itoa(int(peer.character)))
			if err != nil || !found || actor.AccountID != account {
				return errInvalidGameSessionEvent
			}
			return nil
		}
		if err := s.sendCurrentGuildChatFrameChecked(ctx, p, currentOfficialWhisperNotifyOpcode, body, 0, validate); err != nil {
			s.logWarn("dnfbridge party chat recipient unavailable", "party_id", partyID, "target_char_id", peer.character, "error", err)
		}
		return nil
	}
	if p.events == nil || p.events.loop == nil {
		return run()
	}
	if !p.events.active.Load() {
		return errInvalidGameSessionEvent
	}
	ctx := p.ctx
	if ctx == nil {
		ctx = context.Background()
	}
	return p.events.loop.Submit(eventloop.Event{
		Type: "game-party-chat-delivery", Priority: eventloop.PriorityMedium, Context: ctx,
		Data: gameSessionEventTask{source: "game-party-chat-delivery", characterID: peer.character, characterGeneration: peer.generation, async: true, run: run},
	})
}
