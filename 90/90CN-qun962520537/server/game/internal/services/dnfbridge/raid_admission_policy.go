package dnfbridge

import (
	"os"
	"strconv"
	"strings"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/raid"
)

const (
	// raidMinimumMembersEnv caps the ordinary raid player minimum for every raid
	// channel. Empty keeps the policy table value; "pvf"/"off" restores the raw
	// PVF value (a rollback without a rebuild); an integer lowers the cap.
	raidMinimumMembersEnv = "DNFBRIDGE_RAID_MIN_MEMBERS"
	// raidSoloMinimumMembersEnv caps the single-mode player minimum.
	raidSoloMinimumMembersEnv = "DNFBRIDGE_RAID_SOLO_MIN_MEMBERS"
	raidMinimumMembersPVF     = "pvf"
	// raidFiendWarChannelType is the native FiendWar raid channel. It has no
	// single-player mode, so only its ordinary minimum applies.
	raidFiendWarChannelType = 42
)

// raidAdmissionMinimum is the configured player-count ceiling for one raid
// channel. A non-positive cap keeps the PVF value, so the policy can only lower
// a requirement and can never silently raise one.
type raidAdmissionMinimum struct {
	MinimumCap     int
	SoloMinimumCap int
}

// raidAdmissionMinimumTable is the single source of truth for how many players
// each raid channel needs. Ordinary modes must admit a two-player team; Anton
// and Luke single modes are separate one-player modes.
func raidAdmissionMinimumTable(channelType int) (raidAdmissionMinimum, bool) {
	switch channelType {
	case dnfenum.RaidChannelType: // 安图恩攻坚战
		return raidAdmissionMinimum{MinimumCap: 2, SoloMinimumCap: 1}, true
	case dnfenum.HiddenRaidType: // 卢克攻坚战
		return raidAdmissionMinimum{MinimumCap: 2, SoloMinimumCap: 1}, true
	case raidFiendWarChannelType: // 超时空攻坚战
		return raidAdmissionMinimum{MinimumCap: 2}, true
	default:
		return raidAdmissionMinimum{}, false
	}
}

// raidMinimumCapOverride parses one environment override: 0 keeps the table
// value, a positive value replaces the cap, and a negative value disables it so
// the raw PVF value is used.
func raidMinimumCapOverride(name string) int {
	raw := strings.TrimSpace(os.Getenv(name))
	switch strings.ToLower(raw) {
	case "":
		return 0
	case raidMinimumMembersPVF, "off", "disable", "disabled", "legacy", "none":
		return -1
	}
	value, err := strconv.Atoi(raw)
	if err != nil || value < 1 || value > raid.MaxAttackPartyMembers {
		return 0
	}
	return value
}

// currentRaidAdmissionMinimum resolves the policy table plus the rollback
// environment overrides. The boolean reports whether the channel is a raid.
func currentRaidAdmissionMinimum(channelType int) (raidAdmissionMinimum, bool) {
	policy, ok := raidAdmissionMinimumTable(channelType)
	if !ok {
		return raidAdmissionMinimum{}, false
	}
	if override := raidMinimumCapOverride(raidMinimumMembersEnv); override != 0 {
		policy.MinimumCap = override
	}
	if override := raidMinimumCapOverride(raidSoloMinimumMembersEnv); override != 0 {
		policy.SoloMinimumCap = override
	}
	return policy, true
}

// applyRaidAdmissionMinimum lowers the PVF player-count fields to the configured
// policy. It never raises a PVF requirement, so disabling the policy restores
// the shipped values exactly.
func applyRaidAdmissionMinimum(channelType int, rule raid.AdmissionRule) (raid.AdmissionRule, bool) {
	policy, ok := currentRaidAdmissionMinimum(channelType)
	if !ok {
		return rule, false
	}
	if policy.MinimumCap > 0 && rule.MinimumMembers > policy.MinimumCap {
		rule.MinimumMembers = policy.MinimumCap
	}
	if policy.SoloMinimumCap > 0 && rule.SoloMinimumMembers > policy.SoloMinimumCap {
		rule.SoloMinimumMembers = policy.SoloMinimumCap
	}
	if rule.MinimumMembers < 1 {
		rule.MinimumMembers = 1
	}
	if rule.SoloMinimumMembers < 1 {
		rule.SoloMinimumMembers = 1
	}
	if rule.MaximumMembers > 0 && rule.MinimumMembers > rule.MaximumMembers {
		rule.MinimumMembers = rule.MaximumMembers
	}
	if rule.MaximumMembers > 0 && rule.SoloMinimumMembers > rule.MaximumMembers {
		rule.SoloMinimumMembers = rule.MaximumMembers
	}
	return rule, true
}
