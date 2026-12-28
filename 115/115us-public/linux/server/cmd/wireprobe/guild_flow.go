package main

import (
	"context"
	"encoding/hex"
	"errors"
	"fmt"
	"time"
	"unicode"
	"unicode/utf8"

	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/workflow"
)

// 公会创建网关接线。本文件当前只接管 CMD156 名称查重：请求已多次在云服
// events.jsonl 落盘（2026-10-22 23:44 七次 cese，2026-10-26 20:30 玩家同名重试），
// 但网关从不回包，客户端 0x14526e000 回调不触发 ⇒ 点「再次检查」毫无反应，
// 「认证邀请」也被查重标志继续挡住。取证链见
// analysis/tasks/guild-create-button-20261022.md 与 protocol/guild_creation.go 头注。
//
// 731/733/734/68 与 NOTI673/674/71/70 仍在本文件之外：批准关联、创建落库与公会
// 信息回填要单独验收，不能和本批查重应答一起算通过。

const (
	guildNameCheckCMD = 156
	// guildDBTimeout 只覆盖查重这一次读库；与其他流程一致取 5 秒。
	guildDBTimeout = 5 * time.Second
	// guildNameMaxRunes 是原生 DSTR6718（0x14526e035 分支）自己声明的 14 字上限。
	// 该文案写的是「English letters」，但 CN 客户端允许中文名，所以本服只按
	// 「非空、无空白、无控制字符、≤14 字」把关；违禁词表没有可核对的真源，
	// 因此绝不返回 108（DSTR6710 含违禁词），也不另立规则。
	guildNameMaxRunes = 14
	// guildApprovalWindow 是服务端内部申请上限：原生时长未取证（1420 批次
	// timeout_refs.txt 扫 DSTR40159 未命中）。CMD733/734 接线前它不参与任何
	// 用户可见行为，接通前必须用实机时序复核，不能当已确认的原生值。
	guildApprovalWindow = 24 * time.Hour
)

// guildNameError carries the native LE16 reason byte pair back to the dispatcher
// so a rejected name gets the message the client already knows how to show.
type guildNameError struct {
	reason uint16
	err    error
}

func (e guildNameError) Error() string { return e.err.Error() }
func (e guildNameError) Unwrap() error { return e.err }

func guildNameRefusal(reason uint16, format string, args ...any) error {
	return guildNameError{reason: reason, err: fmt.Errorf(format, args...)}
}

// validateGuildName is workflow.GuildCreationPolicy.ValidateName. It runs on the
// Unicode text (after the GBK roundtrip), never on raw wire bytes.
func validateGuildName(name string) error {
	if name == "" {
		return guildNameRefusal(protocol.GuildNameReasonFormat, "guild name is empty")
	}
	if !utf8.ValidString(name) {
		return guildNameRefusal(protocol.GuildNameReasonFormat, "guild name is not valid text")
	}
	if utf8.RuneCountInString(name) > guildNameMaxRunes {
		return guildNameRefusal(protocol.GuildNameReasonFormat, "guild name exceeds %d characters", guildNameMaxRunes)
	}
	for _, r := range name {
		if unicode.IsControl(r) || unicode.IsSpace(r) {
			return guildNameRefusal(protocol.GuildNameReasonFormat, "guild name contains whitespace or control character")
		}
	}
	return nil
}

// validateGuildIntroduction keeps the same structural limits as the name and no
// more: the native introduction length/filter is still unproven, so CMD731 stays
// unwired until it is measured. Empty introduction is allowed (the window can be
// created without one).
func validateGuildIntroduction(text string) error {
	if text == "" {
		return nil
	}
	if !utf8.ValidString(text) {
		return fmt.Errorf("guild introduction is not valid text")
	}
	for _, r := range text {
		if unicode.IsControl(r) {
			return fmt.Errorf("guild introduction contains a control character")
		}
	}
	return nil
}

func guildCreationPolicy() workflow.GuildCreationPolicy {
	return workflow.GuildCreationPolicy{
		ValidateName:         validateGuildName,
		ValidateIntroduction: validateGuildIntroduction,
		ApprovalDeadline: func(from time.Time) (time.Time, error) {
			return from.Add(guildApprovalWindow), nil
		},
	}
}

// newGuildCreationService binds the shared session service to the PVF fee
// snapshot and the storage layer. A missing/invalid [guild create cost] is
// logged at startup and leaves the service nil; the gateway must keep serving
// logins, so an un-assembled guild feature is never a startup failure.
func newGuildCreationService(store *database.Store, rules *catalog.GuildRules) (*workflow.GuildCreationService, error) {
	if store == nil || rules == nil {
		return nil, nil
	}
	return workflow.NewGuildCreationService(store, *rules, guildCreationPolicy())
}

// attachGuildRole runs after the connection owns this character's login lease
// (client_entry.go CMD4 entry). Re-entry on the same connection releases the old
// handle first, and a failure only costs the guild feature.
func (client *gameConnection) attachGuildRole(role database.Character) {
	if client.guild == nil {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), guildDBTimeout)
	defer cancel()
	if client.guildConn != nil {
		if _, err := client.guild.Detach(ctx, client.guildConn); err != nil {
			client.event(map[string]any{"kind": "guild_detach_before_attach_error", "character_id": role.ID, "error": err.Error()})
		}
		client.guildConn = nil
	}
	connection, cancelled, err := client.guild.Attach(ctx, role)
	if err != nil {
		client.event(map[string]any{"kind": "guild_attach_error", "character_id": role.ID, "error": err.Error()})
		return
	}
	client.guildConn = connection
	client.event(map[string]any{"kind": "guild_session_attached", "character_id": role.ID, "recovered_requests": len(cancelled)})
}

// detachGuildSession marks the character offline for guild creation so a stale
// approval cannot survive into the next session. It runs from the connection
// teardown defer, so the write may still fail; the service quarantines the
// request and Sweep retries it.
func (client *gameConnection) detachGuildSession() {
	if client.guild == nil || client.guildConn == nil {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), guildDBTimeout)
	defer cancel()
	cancelled, err := client.guild.Detach(ctx, client.guildConn)
	client.guildConn = nil
	if err != nil {
		client.event(map[string]any{"kind": "guild_detach_error", "error": err.Error()})
		return
	}
	if cancelled != nil {
		client.event(map[string]any{"kind": "guild_session_cancelled", "token": cancelled.Token, "name": cancelled.Name})
	}
}

// dispatchGuild is the gateway entry for the guild creation commands. Only 156
// answers in this build; everything else keeps falling through unchanged so the
// existing evidence logging still records it.
func (client *gameConnection) dispatchGuild(requestData *clientRequest) dispatchAction {
	if requestData.frame.Type != 1 || !requestData.verified || requestData.frame.ID != guildNameCheckCMD {
		return dispatchNext
	}
	return client.guildNameCheck(requestData)
}

func (client *gameConnection) guildNameCheck(requestData *clientRequest) dispatchAction {
	if client.guild == nil || client.guildConn == nil {
		// 服务未装配（PVF 费用缺失）或本连接尚未进角色：保持旧行为，只补一条
		// 可直接定位的事件，不再静默。
		client.event(map[string]any{"kind": "guild_name_check_unavailable", "service": client.guild != nil, "session": client.guildConn != nil})
		return dispatchNext
	}
	rawName, err := protocol.DecodeGuildNameCheckRequest(requestData.plaintext)
	if err != nil {
		client.event(map[string]any{"kind": "guild_name_check_body_rejected", "payload_hex": hex.EncodeToString(requestData.plaintext), "error": err.Error()})
		return client.sendGuildNameCheck(requestData, false, protocol.GuildNameReasonInternal)
	}
	name, err := protocol.GuildNameFromWire(rawName)
	if err != nil {
		client.event(map[string]any{"kind": "guild_name_check_text_rejected", "payload_hex": hex.EncodeToString(rawName), "error": err.Error()})
		return client.sendGuildNameCheck(requestData, false, protocol.GuildNameReasonFormat)
	}
	ctx, cancel := context.WithTimeout(context.Background(), guildDBTimeout)
	defer cancel()
	available, cancelledRequest, err := client.guild.CheckName(ctx, client.guildConn, name)
	if cancelledRequest != nil {
		client.event(map[string]any{"kind": "guild_window_reset", "token": cancelledRequest.Token})
	}
	if err != nil {
		reason := protocol.GuildNameReasonInternal
		var nameErr guildNameError
		switch {
		case errors.As(err, &nameErr):
			reason = nameErr.reason
		case errors.Is(err, database.ErrGuildName):
			reason = protocol.GuildNameReasonTaken
		case errors.Is(err, workflow.ErrGuildOffline), errors.Is(err, workflow.ErrGuildCleanup),
			errors.Is(err, database.ErrGuildBusy), errors.Is(err, database.ErrGuildIdentity):
			// 会话/身份问题不骗客户端说名字不对，走 DSTR832 通用错误。
			reason = protocol.GuildNameReasonInternal
		}
		client.event(map[string]any{"kind": "guild_name_check_error", "name": name, "reason": reason, "error": err.Error()})
		return client.sendGuildNameCheck(requestData, false, reason)
	}
	client.event(map[string]any{"kind": "guild_name_check", "name": name, "available": available})
	return client.sendGuildNameCheck(requestData, available, protocol.GuildNameReasonTaken)
}

// sendGuildNameCheck writes the generic ACK for ID 156. The reply is sent even
// when the check fails: without any frame the client shows nothing at all, and
// the reason code is what makes the native message text appear.
func (client *gameConnection) sendGuildNameCheck(requestData *clientRequest, available bool, reason uint16) dispatchAction {
	body := protocol.GuildNameRefusal(reason)
	if available {
		body = protocol.GuildNameAvailableResponse()
	}
	if err := client.output.send(1, requestData.frame.ID, body); err != nil {
		client.event(map[string]any{"kind": "guild_name_check_write_error", "error": err.Error()})
		return dispatchClose
	}
	return dispatchHandled
}
