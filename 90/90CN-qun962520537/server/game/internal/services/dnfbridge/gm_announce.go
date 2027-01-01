package dnfbridge

// 系统公告发送通道。
//
// 用户要求：内辅快捷键公告 / CDK 全服广播要用「系统公告」样式，不能显示成角色说话。
// 服务端现成的全服公告通道是 megaphone（op118 NOTI118，客户端的那条喇叭/全服公告频道，
// 服务端既有付费喇叭 handleCurrentMegaphone 走的就是它）；这里复用同一条下行帧：
//
//	body = mode(u8) | serverGroup(u8) | 0 | ownerChannel(u8) | senderID(u16) |
//	       name(DSTR,GBK) | message(DSTR,GBK) | groupName(DSTR=nil)
//
// 发送者名固定为配置里的 announceSenderName（默认「系统公告」），senderID 用 0，
// 因此客户端显示的是"系统公告：<文本>"而不是角色名。
//
// 配置（gm/gm-config.json，每次发送时现读，改配置文件即热生效，不需重启）：
//   announceChannel:        "megaphone"（默认，喇叭/全服公告频道）| "chat"（旧版普通聊天回退）
//   announceMegaphoneMode:  11（默认，全服）| 13（同频道）—— 具体外观由客户端模式决定
//   announceSenderName:     "系统公告"（默认）
//
// 命令：`//announce <文本>` / admin gm_command `announce <文本>` = 向所有在线角色发系统公告
// （CDK 兑换全服广播请改调这条命令，不要再走 gmReply 普通聊天）。

import (
	"context"
	"encoding/json"
	"fmt"
	"strings"
	"time"
)

const gmAnnounceChannelMegaphone = "megaphone"
const gmAnnounceChannelChat = "chat"

// gmAnnouncementConfig 是 gm-config.json 里与公告相关的字段。
type gmAnnouncementConfig struct {
	Channel       string `json:"announceChannel"`
	MegaphoneMode int    `json:"announceMegaphoneMode"`
	SenderName    string `json:"announceSenderName"`
}

// gmLoadAnnouncementConfig 现读 gm-config.json（支持 gm 挂载与 configs 回退）。
func gmLoadAnnouncementConfig() gmAnnouncementConfig {
	config := gmAnnouncementConfig{
		Channel:       gmAnnounceChannelMegaphone,
		MegaphoneMode: 11,
		SenderName:    "系统公告",
	}
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return config
	}
	var raw struct {
		AnnounceChannel       string `json:"announceChannel"`
		AnnounceMegaphoneMode *int   `json:"announceMegaphoneMode"`
		AnnounceSenderName    string `json:"announceSenderName"`
	}
	if err := json.Unmarshal(data, &raw); err != nil {
		return config
	}
	if strings.EqualFold(strings.TrimSpace(raw.AnnounceChannel), gmAnnounceChannelChat) {
		config.Channel = gmAnnounceChannelChat
	}
	if raw.AnnounceMegaphoneMode != nil {
		switch *raw.AnnounceMegaphoneMode {
		case 11, 13:
			config.MegaphoneMode = *raw.AnnounceMegaphoneMode
		}
	}
	if name := strings.TrimSpace(raw.AnnounceSenderName); name != "" {
		config.SenderName = name
	}
	return config
}

// gmBuildSystemAnnouncementBody 构造 op118 系统公告帧体（名字/正文按 GBK）。
func gmBuildSystemAnnouncementBody(session *gameSession, mode int, senderName, message string) []byte {
	channel := byte(0)
	if session != nil {
		if value, ok := currentSessionOwnerChannelField(session); ok {
			channel = value
		} else if session.channel.ID > 0 && session.channel.ID <= 255 {
			channel = byte(session.channel.ID)
		}
	}
	name := gmEncodeClientText(senderName)
	text := gmEncodeClientText(message)
	return buildCurrentMegaphoneBody(byte(mode), 0, channel, 0, name, text)
}

// gmSendSystemAnnouncement 给单个在线会话发一条系统公告。
func (s *Service) gmSendSystemAnnouncement(session *gameSession, message string) error {
	if session == nil || session.selectedCharacterID == 0 || strings.TrimSpace(message) == "" {
		return nil
	}
	config := gmLoadAnnouncementConfig()
	if config.Channel == gmAnnounceChannelChat {
		s.gmReply(session, message)
		return nil
	}
	body := gmBuildSystemAnnouncementBody(session, config.MegaphoneMode, config.SenderName, message)
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	if err := s.sendCurrentGuildChatFrame(ctx, session, currentPeerChatNotifyOpcode, body, 0); err != nil {
		s.logWarn("dnfbridge system announcement send failed",
			"char_id", session.selectedCharacterID, "error", err)
		return err
	}
	return nil
}

// gmBroadcastSystemAnnouncement 向所有在线角色发一条系统公告（CDK/后台公告用）。
func (s *Service) gmBroadcastSystemAnnouncement(message string) int {
	message = strings.TrimSpace(message)
	if message == "" {
		return 0
	}
	s.mu.Lock()
	targets := make([]*gameSession, 0, len(s.gameSessions))
	for id, session := range s.gameSessions {
		if session == nil || id == 0 || session.selectedCharacterID != id || session.loginRevoked.Load() {
			continue
		}
		targets = append(targets, session)
	}
	s.mu.Unlock()
	sent := 0
	for _, session := range targets {
		if err := s.gmSendSystemAnnouncement(session, message); err == nil {
			sent++
		}
	}
	return sent
}

// gmAnnounce 是 `//announce <文本>` 命令：全服系统公告（CDK 兑换广播改走这里）。
// 限流：5 秒内相同文本不重复广播，避免连点/脚本把玩家聊天框炸屏。
func (s *Service) gmAnnounce(session *gameSession, args []string) string {
	text := strings.TrimSpace(strings.Join(args, " "))
	if text == "" {
		return "[GM] 用法：//announce <公告文本>"
	}
	now := time.Now()
	s.announceMu.Lock()
	if text == s.lastAnnounceText && now.Sub(s.lastAnnounceAt) < 5*time.Second {
		s.announceMu.Unlock()
		return "[GM] 相同公告 5 秒内已发送过，已限流"
	}
	s.lastAnnounceText = text
	s.lastAnnounceAt = now
	s.announceMu.Unlock()
	sent := s.gmBroadcastSystemAnnouncement(text)
	s.logInfo("dnfbridge system announcement broadcast",
		"text", text, "recipients", sent)
	return fmt.Sprintf("[GM] 系统公告已发送（%d 人在线）", sent)
}
