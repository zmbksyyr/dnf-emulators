package dnfbridge

// 新建角色默认公会（后台热开关）。
//
// 配置存放：DB `dnf_setting_values`，scope `server:guild-defaults:v1`：
//
//	enabled    = "true" / "false"
// guild_name = 目标公会名
//	guild_id   = 目标公会 ID（可选；非 0 时优先按 ID 匹配，按名字兜底）
//
// GM 工作台「系统设置 → 新角色默认公会」保存这一行；本文件在每次建角事务
// 提交后**现读**该 scope（SettingsRepository.Load 直接查库，进程内无缓存），
// 所以后台保存后下一次建角立即生效，不需要重启游戏服。
//
// 语义与活动开关一致：配置值 = 后台最后一次保存值；生效值 = 本次建角现读值。
// 入会失败（公会不存在、已满、配置为空、事务冲突）只记日志，绝不让建角失败。

import (
	"context"
	"strconv"
	"strings"
	"time"

	dnfguild "longheng.io/server/internal/modules/dnf/guild"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

const (
	// defaultGuildSettingsScope 必须与 GM 工作台 gmtool 的 guildDefaultsScope 一致。
	defaultGuildSettingsScope = "server:guild-defaults:v1"
	// 入会事务独立计时：建角请求 ctx 上界只有 createWriteTimeout(3s)，
	// 不能把玩家创建响应和公会事务绑在同一个 deadline 上。
	defaultGuildJoinTimeout = 5 * time.Second
)

type defaultGuildPolicy struct {
	Enabled   bool
	GuildName string
	GuildID   uint32
}

// active 表示开关已打开且配置了可用的目标公会。
func (p defaultGuildPolicy) active() bool {
	return p.Enabled && (p.GuildName != "" || p.GuildID != 0)
}

func parseDefaultGuildPolicy(record dnfrepo.SettingsRecord) defaultGuildPolicy {
	policy := defaultGuildPolicy{
		Enabled:   strings.EqualFold(strings.TrimSpace(record.Values["enabled"]), "true"),
		GuildName: strings.TrimSpace(record.Values["guild_name"]),
	}
	if id, err := strconv.ParseUint(strings.TrimSpace(record.Values["guild_id"]), 10, 32); err == nil {
		policy.GuildID = uint32(id)
	}
	return policy
}

// loadDefaultGuildPolicy 每次调用都直接读 DB，保证后台改完立即生效。
func (s *Service) loadDefaultGuildPolicy(ctx context.Context, repos dnfrepo.Group) (defaultGuildPolicy, error) {
	if repos.Settings == nil {
		return defaultGuildPolicy{}, dnfguild.ErrRepositoryUnavailable
	}
	record, found, err := repos.Settings.Load(ctx, defaultGuildSettingsScope)
	if err != nil {
		return defaultGuildPolicy{}, err
	}
	if !found {
		return defaultGuildPolicy{}, nil
	}
	return parseDefaultGuildPolicy(record), nil
}

// defaultGuildTarget 按配置定位目标公会：非 0 的 ID 优先，找不到再按名字兜底。
func defaultGuildTarget(registry *dnfguild.Registry, policy defaultGuildPolicy) (*dnfguild.Guild, bool) {
	if registry == nil {
		return nil, false
	}
	if policy.GuildID != 0 {
		if guild, found := registry.GuildByID(policy.GuildID); found {
			return guild, true
		}
	}
	if policy.GuildName == "" {
		return nil, false
	}
	return registry.GuildByName(policy.GuildName)
}

// joinDefaultGuildInRegistry 在已加锁的注册表上完成入会。
// 已经在该公会时返回 joined=false 且 err=nil（幂等，不重复写）。
func joinDefaultGuildInRegistry(registry *dnfguild.Registry, policy defaultGuildPolicy, character dnfrepo.CharacterRecord, now time.Time) (guild *dnfguild.Guild, joined bool, err error) {
	target, found := defaultGuildTarget(registry, policy)
	if !found {
		return nil, false, dnfguild.ErrGuildNotFound
	}
	if current, _, member := registry.GuildForCharacter(character.CharacterID); member {
		if current.ID == target.ID {
			return target, false, nil
		}
		return nil, false, dnfguild.ErrAlreadyMember
	}
	if _, err = registry.JoinDirect(target.ID, character, now); err != nil {
		return nil, false, err
	}
	return target, true, nil
}

// joinDefaultGuildAfterCreate 在建角事务提交后把新角色加入默认公会。
// best effort：任何失败只记日志，调用方继续成功返回。
func (s *Service) joinDefaultGuildAfterCreate(ctx context.Context, repos dnfrepo.Group, record dnfrepo.CharacterRecord) {
	if s == nil || record.CharacterID == "" {
		return
	}
	policy, err := s.loadDefaultGuildPolicy(ctx, repos)
	if err != nil {
		s.logWarn("dnfbridge default guild policy load failed",
			"character_id", record.CharacterID, "error", err)
		return
	}
	if !policy.active() {
		if policy.Enabled {
			s.logWarn("dnfbridge default guild enabled without target guild",
				"character_id", record.CharacterID)
		}
		return
	}
	if repos.Guild == nil {
		s.logWarn("dnfbridge default guild unit of work unavailable",
			"character_id", record.CharacterID)
		return
	}
	joinCtx, cancel := context.WithTimeout(context.WithoutCancel(ctx), defaultGuildJoinTimeout)
	defer cancel()
	owners := []dnfrepo.GuildOwner{{AccountID: record.AccountID, CharacterID: record.CharacterID}}
	now := s.gameplayNow()
	var target *dnfguild.Guild
	joined := false
	err = dnfguild.Update(joinCtx, repos.Guild, owners, now, func(tx dnfrepo.Group, registry *dnfguild.Registry) error {
		character, found, loadErr := tx.Character.Load(joinCtx, record.CharacterID)
		if loadErr != nil {
			return loadErr
		}
		if !found {
			return dnfguild.ErrCharacterNotFound
		}
		var joinErr error
		target, joined, joinErr = joinDefaultGuildInRegistry(registry, policy, character, now)
		return joinErr
	})
	if err != nil {
		s.logWarn("dnfbridge default guild join failed",
			"character_id", record.CharacterID,
			"guild_name", policy.GuildName,
			"guild_id", policy.GuildID,
			"error", err)
		return
	}
	if joined && target != nil {
		s.logInfo("dnfbridge default guild joined",
			"character_id", record.CharacterID,
			"guild_id", target.ID,
			"guild_name", target.Name)
	}
}
