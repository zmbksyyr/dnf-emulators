package dnfbridge

// 决斗场「推荐技能」引导公告每次进道场都重弹 —— 最小修复。
//
// 现场取证（测试服 44.114 packet_log，2026-11-26 21:28，真实客户端 + 内辅 v7）：
//   - 用户点「开始游戏」前后，客户端只发了 **op50 MAKE_PVP_ROOM**（legacy，22B），
//     服务端正常建房（game-pvp-make-room-complete）+ 下发 op41 房间信息；
//     全程 **没有** 520/521/570 匹配上行，也 **没有** 477/1431 公告确认上行。
//   - 每次走入 `TownID=10 / AreaID=4`（道场=决斗练习区），服务端都会在 op24 之前
//     下发 `1229`（道场技能模式）＋`1230`（道场两页技能备份）：
//       21:28:24.307  SEND msg_id=1229 body=00
//       21:28:53.735  SEND msg_id=1229 body=00   ← 又一次进道场
//     客户端在这两条之后弹出「公告：尊敬的勇士：我们为您准备了决斗场推荐技能，
//     请查看决斗场技能介绍」（单按钮「决斗场技能指引」）。
//   - `1229` 的 body 就是 `pvp_dojo_skill_mode`（见 modules/dnf/pvp/dojo.go）：
//     **0 = 教程/推荐技能树**（native sub_10938F0 只在 mode 0 打开教程技能树），
//     1/2 = 玩家之后做的「复制到刷图页 / 关闭不改」选择（C2S1266）。
//   - 本缺陷：我们的角色从未做过 C2S1266 选择 ⇒ stats 里没有
//     `pvp_dojo_skill_mode`（默认 0）⇒ 每次进道场都报 mode 0，客户端每次都认为
//     "系统刚给你准备了一套推荐技能"，于是每次点「开始游戏」（会先进道场/练习区）
//     都弹同一条公告，永远不结束。
//
// 修复口径（最小、可回滚、不动技能数据）：
//   - **第一次**进道场：照旧报 mode 0（保留官方"首次进决斗场弹一次技能指引"的正常行为），
//     同时在角色 stats 记 `pvp_dojo_skill_guide_seen=1`；
//   - **之后**再进道场：若玩家仍未做过 C2S1266 选择（mode 仍是 0），服务端按
//     「关闭=不复制」（mode 2）落库后再报 1229；`ApplyDojoSkillChoice` 的 mode 2
//     语义就是"不改任何技能"，因此刷图/决斗技能页与存档完全不变，
//     只是不再把"推荐/教程技能树"状态报给客户端 ⇒ 公告不再重弹。
//   - 玩家真做了 C2S1266（mode 1/2）时本修复一律不干预。
//   - `DNFBRIDGE_PVP_DOJO_GUIDE_ONCE=off` 可整条回退到修复前行为。

import (
	"context"
	"os"
	"strings"
	"time"

	dnfpvp "longheng.io/server/internal/modules/dnf/pvp"
	repo "longheng.io/server/internal/modules/dnf/repository"
)

const (
	// 与 pvp 模块的 DojoSkillModeKey 配套：记录"首次推荐技能引导已经报过"。
	currentPVPDojoGuideSeenKey = "pvp_dojo_skill_guide_seen"
	// env 开关：off/none/-/0/false/disable 时完全回退（不写任何 stats、不改 1229 内容）。
	currentPVPDojoGuideOnceEnvKey = "DNFBRIDGE_PVP_DOJO_GUIDE_ONCE"
	// 第二次及以后进道场时自动落库的模式：2 = 关闭复制（不改任何技能，见 ApplyDojoSkillChoice）。
	currentPVPDojoGuideClosedMode = byte(2)
)

func currentPVPDojoGuideOnceEnabled() bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(currentPVPDojoGuideOnceEnvKey))) {
	case "off", "none", "-", "0", "false", "disable", "disabled":
		return false
	default:
		return true
	}
}

// promoteCurrentPVPDojoGuideOnce 在"进道场前"调整 pvp_dojo_skill_mode：
//   - mode != 0：玩家已做过选择，不动；
//   - mode == 0 且从未报过引导：记 seen=1，保持 mode 0（本次照旧弹一次）；
//   - mode == 0 且已报过：落 mode=2（关闭复制，不改技能）后再让 1229 报 2。
//
// 返回的 character 可能是更新后的副本（调用方后续读 stats 时用得上）。
// 所有失败只返回错误，由调用方决定是否打断进入场景；本修复不改变技能数据，
// 因此调用方在错误时按修复前行为继续即可（mode 0 照旧报，最坏退化为旧 bug）。
func (s *Service) promoteCurrentPVPDojoGuideOnce(ctx context.Context, session *gameSession, character repo.CharacterRecord) (repo.CharacterRecord, error) {
	if !currentPVPDojoGuideOnceEnabled() || session == nil || character.CharacterID == "" ||
		dnfpvp.DojoSkillMode(character) != 0 {
		return character, nil
	}
	repos, ok := s.repositoryGroup()
	if !ok || repos.Character == nil || repos.CharacterSettlement == nil {
		return character, nil
	}
	if character.AccountID != session.accountID {
		return character, nil
	}
	if character.Stats != nil && character.Stats[currentPVPDojoGuideSeenKey] != 0 {
		if err := dnfpvp.SaveDojoSkillMode(ctx, repos, character.AccountID, character.CharacterID,
			currentPVPDojoGuideClosedMode, s.gameplayNow()); err != nil {
			return character, err
		}
		updated := repo.CloneCharacter(character)
		if updated.Stats == nil {
			updated.Stats = map[string]int64{}
		}
		updated.Stats[dnfpvp.DojoSkillModeKey] = int64(currentPVPDojoGuideClosedMode)
		s.logGameEvent(session, "game-pvp-dojo-guide-once-closed",
			"character_id", character.CharacterID,
			"dojo_skill_mode", currentPVPDojoGuideClosedMode,
			"reason", "second_or_later_dojo_entry_after_recommended_skill_guide",
			"skills_unchanged", true)
		return updated, nil
	}
	updated := repo.CloneCharacter(character)
	if updated.Stats == nil {
		updated.Stats = map[string]int64{}
	}
	updated.Stats[currentPVPDojoGuideSeenKey] = 1
	updated.UpdatedAt = time.Now().UTC()
	if err := repo.SaveCharacterFields(ctx, repos.Character, updated, repo.CharacterFieldStats); err != nil {
		return character, err
	}
	s.logGameEvent(session, "game-pvp-dojo-guide-once-first-offer",
		"character_id", character.CharacterID,
		"dojo_skill_mode", 0,
		"reason", "first_dojo_entry_keeps_native_recommended_skill_guide_once")
	return updated, nil
}
