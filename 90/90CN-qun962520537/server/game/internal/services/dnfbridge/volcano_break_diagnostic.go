package dnfbridge

// 黑火山「打字破防」一次性取证（2026-12-07 凌晨）。
//
// 现场结论已确认：玛特伽 proc.act 的破防分支同时依赖
//   ① 绿名怪(64079/64084) 是否清空
//   ② 四个魔法阵对象的 raid symbol 20000-20003
// 而服务端符号表只有 id<=129，从不写这四个符号。
//
// 本文件只做取证，不改任何判定：
//   1. 火山房(219) 内的**全部**上行命令：opcode / body_len / 前 24 字节 hex（每会话前 300 条）
//   2. 火山房内的怪物死亡事件：怪物序号与运行时对象键
//   3. 服务端每次写 raid 符号：(id, value)
//
// 判读：如果客户端"引字入阵"有上行包，就会在 (1) 里出现；绿名怪死亡在 (2) 里出现；
// 若 (3) 里始终没有 20000-20003，则确认服务端从未投影这四个符号。

import (
	"encoding/hex"
)

const volcanoDiagnosticDungeonID = 219
const volcanoDiagnosticMaxPackets = 300

// inVolcanoDiagnosticDungeon 判断该会话当前是否在安徒恩黑色火山(219)。
func (s *Service) inVolcanoDiagnosticDungeon(session *gameSession) bool {
	if session == nil {
		return false
	}
	session.dungeon.mu.Lock()
	runtime := session.dungeon.runtime
	session.dungeon.mu.Unlock()
	return runtime != nil && runtime.Dungeon.ID == volcanoDiagnosticDungeonID
}

// logVolcanoInbound 记录火山房内的上行命令（有界）。
func (s *Service) logVolcanoInbound(session *gameSession, msgID uint16, classification byte, body []byte) {
	if session == nil {
		return
	}
	session.volcanoDiagCount++
	if session.volcanoDiagCount > volcanoDiagnosticMaxPackets {
		return
	}
	limit := len(body)
	if limit > 24 {
		limit = 24
	}
	s.logInfo("dnfbridge volcano break diag",
		"stage", "inbound",
		"conn_id", session.connID,
		"char_id", session.selectedCharacterID,
		"msg_id", msgID,
		"class", classification,
		"body_len", len(body),
		"body_hex", hex.EncodeToString(body[:limit]))
}

// logVolcanoMonsterDeath 记录火山房内的怪物死亡事件。
func (s *Service) logVolcanoMonsterDeath(session *gameSession, monsterIndex uint16, objectKey uint32) {
	if session == nil {
		return
	}
	session.volcanoDeathCount++
	if session.volcanoDeathCount > volcanoDiagnosticMaxPackets {
		return
	}
	s.logInfo("dnfbridge volcano break diag",
		"stage", "monster_death",
		"conn_id", session.connID,
		"char_id", session.selectedCharacterID,
		"monster_index", monsterIndex,
		"object_key", objectKey)
}

// logVolcanoSymbolWrite 记录服务端写出的 raid 符号。
func (s *Service) logVolcanoSymbolWrite(session *gameSession, symbolID uint32, value uint32) {
	if session == nil {
		return
	}
	session.volcanoSymbolCount++
	if session.volcanoSymbolCount > volcanoDiagnosticMaxPackets {
		return
	}
	s.logInfo("dnfbridge volcano break diag",
		"stage", "symbol_write",
		"conn_id", session.connID,
		"char_id", session.selectedCharacterID,
		"symbol_id", symbolID,
		"value", value)
}
