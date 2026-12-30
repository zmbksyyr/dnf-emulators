package dnfbridge

// 城镇同屏（频道内有人上线）诊断：把原本只在 packet_log 打开时才记录的同屏下发事件
// 提升为常规 INFO 日志，用于定位"频道内有人上线就弹出该角色面板"的现场。
//
// 背景：`game-town-copresence-actor-state-send` 等事件走 logPacketEvent，而
// DNFBRIDGE_PACKET_LOG 关闭时会被整类丢弃，导致线上根本读不到"给谁发了谁的什么体"。
// 这里只放行少量标量字段，不改任何下发行为。
//
// 判读：
//   - `game-town-copresence-broadcast`      谁上线、同屏有几个对端
//   - `game-town-copresence-pair`           一对方向（新来者→已有玩家 / 反之）
//   - `game-town-copresence-actor-state-send` 实际下发的 mode0/mode1 体长度（面板数据源）
//   - `game-town-copresence-actor-state-failed` 下发失败及原因

const (
	townCopresenceBroadcastKind      = "game-town-copresence-broadcast"
	townCopresencePairKind           = "game-town-copresence-pair"
	townCopresenceActorStateKind     = "game-town-copresence-actor-state-send"
	townCopresenceActorStateFailKind = "game-town-copresence-actor-state-failed"
	townCopresenceEnterNoticeKind    = "game-town-copresence-enter-0x0017"
)

func isTownCopresenceDiagnostic(kind string) bool {
	switch kind {
	case townCopresenceBroadcastKind, townCopresencePairKind, townCopresenceActorStateKind,
		townCopresenceActorStateFailKind, townCopresenceEnterNoticeKind:
		return true
	}
	return false
}

// townCopresenceDiagnosticFieldAllowed 只保留能判读"谁给谁发了什么"的标量字段。
func townCopresenceDiagnosticFieldAllowed(key string, value any) bool {
	switch key {
	case "conn_id", "source", "direction", "channel_id", "town_id", "area_id",
		"new_char_id", "peer_char_id", "target_char_id", "actor_char_id",
		"actor_channel_id", "object_key", "remote_owner", "party_frame",
		"mode0_body_len", "mode1_body_len", "body_source", "peers", "actor_level",
		"area_state", "error":
		switch value.(type) {
		case string, int, int32, int64, uint16, uint32, bool, error:
			return true
		}
	}
	return false
}

func (s *Service) logTownCopresenceDiagnostic(kind string, fields ...any) {
	if s == nil || !isTownCopresenceDiagnostic(kind) {
		return
	}
	args := []any{"kind", kind}
	for i := 0; i+1 < len(fields); i += 2 {
		key, ok := fields[i].(string)
		if ok && townCopresenceDiagnosticFieldAllowed(key, fields[i+1]) {
			args = append(args, key, fields[i+1])
		}
	}
	s.logInfo("dnfbridge town copresence diagnostic", args...)
}
