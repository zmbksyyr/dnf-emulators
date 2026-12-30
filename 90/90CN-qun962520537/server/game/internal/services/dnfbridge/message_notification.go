package dnfbridge

// notify_message 管理动作：把一行文本只投递给指定在线角色的会话。
//
// 用途（任务C）：侧车在线奖励发奖成功后给本人发一条「在线奖励」提示，绝不全服。
// 用户要求默认显示在**游戏聊天窗**里的系统消息（sender 为系统，不是玩家自己说话）：
//   - chat（默认）：复用本机 EXE 原生系统文字帧（NOTI12 type=0 / sender=0xFFFF /
//     channel=0 / GBK message），客户端在聊天窗口里显示成"系统"文本，无发送者名字。
//     该形状已被 dungeon_rift_quest_notice_test.go 等现有测试锁定；
//   - personal_announce：顶部系统公告（op118 megaphone 帧，复用
//     gmSendSystemAnnouncement），只发给本人，作为聊天框不可用时的回退选项；
//   - green（别名 chat_green）：复用"公会聊天样式"帧（NOTI65 type=6，sender 名
//     "系统"，channel 取本人当前频道），客户端把公会消息渲染为**绿色**。与 chat 的
//     原生系统文字相比只多一个发送者名，但颜色由客户端的公会消息渲染路径决定。
//     注意：NOTI65 = opcode 65，需要客户端 opcode 位图开启 65 位才能看到；未打
//     该位图补丁的客户端会静默丢弃（与原公会聊天显示问题同源），故仅在配套客户端
//     上可见。服务端只发本人、不做任何广播。
//
// 会话推送骨架与 mailbox/wallet 通知一致：onlineGameSessionCharacterSnapshot →
// tryPostGameSessionCharacterEvent → boundGameSessionCharacterCurrent。
// 离线返回 online=false，不算错误（侧车降级只记日志）。

import (
	"context"
	"errors"
	"strings"
	"unicode/utf8"

	"golang.org/x/text/encoding/simplifiedchinese"
)

const (
	gmNotifyMessageChannelChat             = "chat"
	gmNotifyMessageChannelPersonalAnnounce = "personal_announce"
	gmNotifyMessageChannelGreen            = "green"
	gmNotifyMessageMaxRunes                = 500
	// 本机 EXE 的聊天文字缓冲区按宽字符计 256；GBK 下取 240 字节保守上限，
	// 与 town_quest_text.go 的原生系统文字限制保持一致。
	gmNotifySystemChatMaxBytes = 240
	// 公会聊天帧（NOTI65 type=6）的发送者名与消息长度上限：名字 <=30 字节、
	// 消息 <=255 字节（见 guild_chat.go 的请求校验）。绿色提示固定用"系统"作
	// 发送者名（GBK 4 字节），消息复用 gmEncodeSystemChatText 的 240 字节上限。
	gmNotifyGreenSenderName = "系统"
)

var errGmNotifyMessageInvalid = errors.New("dnf notify_message content is invalid")

// gmNormalizeNotifyMessage 校验通道与文本；返回归一化后的 (channel, text)。
// 默认通道 = chat（聊天框系统消息），与用户最新要求一致。
// green / chat_green 归一化为同一个新常量 gmNotifyMessageChannelGreen。
func gmNormalizeNotifyMessage(channel, text string) (string, string, error) {
	channel = strings.ToLower(strings.TrimSpace(channel))
	switch channel {
	case "", gmNotifyMessageChannelChat:
		channel = gmNotifyMessageChannelChat
	case gmNotifyMessageChannelPersonalAnnounce:
	case gmNotifyMessageChannelGreen, "chat_green":
		channel = gmNotifyMessageChannelGreen
	default:
		return "", "", errGmNotifyMessageInvalid
	}
	text = strings.TrimSpace(text)
	if text == "" || !utf8.ValidString(text) || utf8.RuneCountInString(text) > gmNotifyMessageMaxRunes {
		return "", "", errGmNotifyMessageInvalid
	}
	return channel, text, nil
}

// gmEncodeSystemChatText 把服务端 UTF-8 文本编码成聊天框系统文字能接受的 GBK
// 字节串（<=240 字节，且不截断多字节字符）。
func gmEncodeSystemChatText(text string) []byte {
	encoded := gmEncodeClientText(text)
	if len(encoded) > gmNotifySystemChatMaxBytes {
		encoded = encoded[:gmNotifySystemChatMaxBytes]
		// 丢掉可能被截断的半个 GBK 双字节字符（最多回退 2 字节）。
		for trim := 0; trim < 2 && len(encoded) > 0; trim++ {
			if _, err := simplifiedchinese.GBK.NewDecoder().Bytes(encoded); err == nil {
				break
			}
			encoded = encoded[:len(encoded)-1]
		}
	}
	return encoded
}

// buildCurrentSystemChatTextBody 构造本机 EXE 的原生系统文字帧体：
//
//	type(u8)=0 | sender(u16)=0xFFFF | channel(u8)=0 | message(DSTR,GBK) | extra(DSTR=nil)
//
// type=0 时客户端直接显示原文、不使用发送者名称（与 town_quest_text.go /
// wedding_invitation_timeout.go 已验证的形状一致）。
func buildCurrentSystemChatTextBody(message []byte) []byte {
	var writer packetWriter
	writer.writeByte(0)
	writer.writeUint16(0xFFFF)
	writer.writeByte(0)
	writer.writeRawDstr(message)
	writer.writeRawDstr(nil)
	return writer.bytes()
}

// sendCurrentSystemChatText 只给一个会话发送聊天框系统消息（不广播）。
func (s *Service) sendCurrentSystemChatText(session *gameSession, text string) error {
	if session == nil || strings.TrimSpace(text) == "" {
		return nil
	}
	encoded := gmEncodeSystemChatText(text)
	if len(encoded) == 0 {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	return s.sendCurrentGuildChatFrame(ctx, session, currentAreaChatNotifyOpcode,
		buildCurrentSystemChatTextBody(encoded), 0)
}

// buildCurrentGreenGuildChatBody 构造"公会聊天样式"帧体（NOTI65 type=6），完全复
// 用已验证的公会聊天帧形状，仅把发送者固定为"系统"：
//
//	type(u8)=6 | result(u8)=0 | decoration(u8)=0 | childrenMark(u8)=0 |
//	sender(DSTR,GBK="系统") | channel(u8)=本人频道 | message(DSTR,GBK) | extra(DSTR=nil)
//
// 客户端把 type=6 的公会消息渲染为绿色，因此本帧在聊天窗中显示为绿色系统提示。
func buildCurrentGreenGuildChatBody(channel byte, message []byte) []byte {
	return buildCurrentGuildChatBody(channel, gmEncodeClientText(gmNotifyGreenSenderName), message)
}

// sendCurrentGreenGuildChatText 只给目标本人会话发送一条"公会样式"绿色系统提示。
func (s *Service) sendCurrentGreenGuildChatText(session *gameSession, text string) error {
	if session == nil || strings.TrimSpace(text) == "" {
		return nil
	}
	encoded := gmEncodeSystemChatText(text)
	if len(encoded) == 0 {
		return nil
	}
	// 频道字节与真实公会/队伍聊天一致，取本人当前频道；装不进 u8 时回退落点/0。
	channel, _ := currentSessionOwnerChannelField(session)
	body := buildCurrentGreenGuildChatBody(channel, encoded)
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	if err := s.sendCurrentGuildChatFrame(ctx, session, currentOfficialWhisperNotifyOpcode, body, 0); err != nil {
		return err
	}
	s.logInfo("dnfbridge admin green chat notification sent",
		"conn_id", session.connID,
		"char_id", session.selectedCharacterID,
		"channel", channel,
		"msg_id", currentOfficialWhisperNotifyOpcode,
		"body_len", len(body))
	return nil
}

// queueMessageForOnlineRecipient 只向目标角色自己的在线会话投递一行文本。
func (s *Service) queueMessageForOnlineRecipient(characterID uint16, text, channel string) (bool, error) {
	channel, text, err := gmNormalizeNotifyMessage(channel, text)
	if err != nil {
		return false, err
	}
	identity, online := s.onlineGameSessionCharacterSnapshot(characterID)
	if !online {
		s.logInfo("dnfbridge admin notify_message recipient offline",
			"char_id", characterID, "channel", channel)
		return false, nil
	}
	err = s.tryPostGameSessionCharacterEvent(identity.session, "notify-message", identity.character, identity.generation, func() error {
		if !s.boundGameSessionCharacterCurrent(identity) {
			return nil
		}
		switch channel {
		case gmNotifyMessageChannelPersonalAnnounce:
			return s.gmSendSystemAnnouncement(identity.session, text)
		case gmNotifyMessageChannelGreen:
			return s.sendCurrentGreenGuildChatText(identity.session, text)
		default:
			return s.sendCurrentSystemChatText(identity.session, text)
		}
	})
	return true, err
}
