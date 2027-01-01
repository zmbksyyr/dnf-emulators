package dnfbridge

// 当前客户端"签到"活动的实际协议入口（op1424 探针 + 2370/2208/331 响应）。
//
// 签到请求样例
//
//	dnfbridge unhandled latest game command cmd=1 type=1424
//	  runtime_cmd_name=ENUM_CMDPACKET_DAILY_ATTENDANCE_CHECK_REQ body_len=1044
//
// 用户明确要热配置的活动是 2347（累计在线/228）、2208（每周签到）、2370（每日签到），
// 不是旧版 331。op1424 是客户端"签到"按钮的上行请求，最可能对应 2370 每日签到窗口。
//
// 默认行为（attendance1424 缺省）：记录完整请求体 -> 触发 2370 每日签到状态下发
//（复用现有 op1206 37 字节状态帧，并把已完成天数的每日奖励按 gm-config 热配置自动发邮件）
// -> 再触发 2208 每周签到状态下发（op1093 459 字节）。这些状态帧都是服务端原本就会发的
// 通知，客户端已证实能消费；用它们回应"打开签到窗口"的请求，不引入新的未知帧，
// 避免客户端解析异常。
//
// 全部行为从 gm-config.json 的 `attendance1424` 热读，改配置立即生效、不需要重启：
//
//	{"attendance1424": {
//	   "enabled": true,
//	   "monthly": true,          // 响应时补发 2370 每日签到状态（默认 true）
//	   "monthlyClaim": false,    // 响应时顺带领取 2370 累计档奖励（7/14/21）
//	   "weekly": true,           // 响应时补发 2208 每周签到状态（默认 true）
//	   "ordinary": false,        // 旧版 331 行为（默认关闭，用户不用 331）
//	   "statusMsgId": 1379,      // 旧 331 状态帧（仅在 ordinary=true 时使用）
//	   "bodyHex": "",            // 非空：额外直接发这段十六进制（实验用）
//	   "legacyStatus": false,    // 旧 331 op1386 9 字节状态
//	   "ackMsgId": 0, "ackBodyHex": ""
//	}}

import (
	"encoding/binary"
	"encoding/hex"
	"encoding/json"

	onlineevent "longheng.io/server/internal/modules/dnf/onlineevent"
)

const (
	gmDailyAttendance1424Key            = "attendance1424"
	gmDailyAttendance1424DefaultMsgID   = 1379
	gmDailyAttendance1424StatusBodySize = 33
	gmDailyAttendance1424RequestOpcode  = 1424
)

type gmDailyAttendance1424Config struct {
	Enabled      bool
	Monthly      bool
	MonthlyClaim bool
	Weekly       bool
	Ordinary     bool
	StatusMsgID  uint16
	BodyHex      string
	LegacyStatus bool
	AckMsgID     uint16
	AckBodyHex   string
}

func gmLoadDailyAttendance1424Config() gmDailyAttendance1424Config {
	config := gmDailyAttendance1424Config{
		Enabled:     true,
		Monthly:     true,
		Weekly:      true,
		StatusMsgID: gmDailyAttendance1424DefaultMsgID,
	}
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return config
	}
	var raw struct {
		Attendance1424 *struct {
			Enabled      *bool  `json:"enabled"`
			Monthly      *bool  `json:"monthly"`
			MonthlyClaim *bool  `json:"monthlyClaim"`
			Weekly       *bool  `json:"weekly"`
			Ordinary     *bool  `json:"ordinary"`
			StatusMsgID  *int64 `json:"statusMsgId"`
			BodyHex      string `json:"bodyHex"`
			LegacyStatus *bool  `json:"legacyStatus"`
			AckMsgID     *int64 `json:"ackMsgId"`
			AckBodyHex   string `json:"ackBodyHex"`
		} `json:"attendance1424"`
	}
	if err := json.Unmarshal(data, &raw); err != nil || raw.Attendance1424 == nil {
		return config
	}
	cfg := raw.Attendance1424
	if cfg.Enabled != nil {
		config.Enabled = *cfg.Enabled
	}
	if cfg.Monthly != nil {
		config.Monthly = *cfg.Monthly
	}
	if cfg.MonthlyClaim != nil {
		config.MonthlyClaim = *cfg.MonthlyClaim
	}
	if cfg.Weekly != nil {
		config.Weekly = *cfg.Weekly
	}
	if cfg.Ordinary != nil {
		config.Ordinary = *cfg.Ordinary
	}
	if cfg.StatusMsgID != nil && *cfg.StatusMsgID > 0 && *cfg.StatusMsgID <= 65535 {
		config.StatusMsgID = uint16(*cfg.StatusMsgID)
	}
	if cfg.LegacyStatus != nil {
		config.LegacyStatus = *cfg.LegacyStatus
	}
	if cfg.AckMsgID != nil && *cfg.AckMsgID > 0 && *cfg.AckMsgID <= 65535 {
		config.AckMsgID = uint16(*cfg.AckMsgID)
	}
	config.BodyHex = cfg.BodyHex
	config.AckBodyHex = cfg.AckBodyHex
	return config
}

// buildCurrentDailyAttendance1424Status 按 331 账号状态生成 33 字节状态帧（仅 ordinary 模式用）。
func buildCurrentDailyAttendance1424Status(state onlineevent.OrdinarySnapshot) []byte {
	body := make([]byte, gmDailyAttendance1424StatusBodySize)
	if state.Days > 0 {
		body[0] = 1
	}
	binary.LittleEndian.PutUint32(body[1:], 331)
	for i := 0; i < 28; i++ {
		switch {
		case uint32(i) < state.Claimed:
			body[5+i] = 2
		case uint32(i) == state.Claimed && state.CanClaim:
			body[5+i] = 1
		}
	}
	return body
}

// handleCurrentDailyAttendanceCheck1424 处理客户端"签到"上行请求。
func (s *Service) handleCurrentDailyAttendanceCheck1424(session *gameSession, op uint16, classification byte, body []byte) (bool, error) {
	if s == nil || s.options.currentClientVersion != "official-24.9" || op != gmDailyAttendance1424RequestOpcode {
		return false, nil
	}
	if classification != 1 {
		return true, nil
	}
	if session == nil || session.selectedCharacterID == 0 {
		return true, nil
	}
	bodyHex := ""
	if len(body) > 0 {
		bodyHex = hex.EncodeToString(body)
	}
	s.logGameEvent(session, "game-daily-attendance-1424-request",
		"body_len", len(body), "body_hex", bodyHex)

	config := gmLoadDailyAttendance1424Config()
	if !config.Enabled {
		return true, nil
	}

	// 1) 2370 每日签到：下发 op1206 状态（37B），并按热配置发放已完成天数的每日奖励。
	if config.Monthly {
		if err := s.sendCurrentMonthlyAttendance(session, config.MonthlyClaim); err != nil {
			s.logGameEvent(session, "game-daily-attendance-1424-monthly-failed", "error", err)
		} else {
			s.logGameEvent(session, "game-daily-attendance-1424-monthly-sent",
				"claim_bonus", config.MonthlyClaim)
		}
	}
	// 2) 2208 每周签到：下发 op1093 状态（459B）。
	if config.Weekly {
		if err := s.sendCurrentWeeklyAttendance(session, false, false); err != nil {
			s.logGameEvent(session, "game-daily-attendance-1424-weekly-failed", "error", err)
		} else {
			s.logGameEvent(session, "game-daily-attendance-1424-weekly-sent")
		}
	}

	// 3) 旧版 331（默认关闭，用户明确不用 331）。
	if config.Ordinary {
		state, err := s.settleCurrentOrdinaryAttendance(session, true, false)
		if err != nil {
			s.logGameEvent(session, "game-daily-attendance-1424-settle-failed", "error", err)
		} else {
			if config.BodyHex != "" {
				if raw, decodeErr := hex.DecodeString(config.BodyHex); decodeErr == nil {
					if sendErr := s.sendGameUpperRawClass(session, config.StatusMsgID, raw, 0); sendErr != nil {
						return true, sendErr
					}
				}
			} else {
				status := buildCurrentDailyAttendance1424Status(state)
				if sendErr := s.sendGameUpperRawClass(session, config.StatusMsgID, status, 0); sendErr != nil {
					return true, sendErr
				}
			}
			if config.LegacyStatus {
				if sendErr := s.sendGameUpperRawClass(session, 1386, buildCurrentOrdinaryAttendanceBody(state), 0); sendErr != nil {
					return true, sendErr
				}
			}
		}
	}

	// 4) 可选额外应答帧（用于试探客户端期望的成功回包）。
	if config.AckMsgID != 0 {
		ack := []byte{}
		if config.AckBodyHex != "" {
			if raw, decodeErr := hex.DecodeString(config.AckBodyHex); decodeErr == nil {
				ack = raw
			}
		}
		if sendErr := s.sendGameUpperRawClass(session, config.AckMsgID, ack, 1); sendErr != nil {
			return true, sendErr
		}
		s.logGameEvent(session, "game-daily-attendance-1424-ack-sent",
			"msg_id", config.AckMsgID, "body_hex", hex.EncodeToString(ack))
	}
	return true, nil
}
