package dnfbridge

import (
	"longheng.io/server/internal/modules/dnf/channelcatalog"
	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/raid"
	"testing"
	"time"
)

func TestRaidStatusRejectsStaleRunsAndWrongBuffTarget(t *testing.T) {
	ch := channelcatalog.Channel{ID: 23, Type: dnfenum.RaidChannelType}
	actor := &gameSession{accountID: "test-leader", selectedCharacterID: 5, characterGeneration: 3, channel: ch}
	b := &runtimeRaidBattle{InstanceID: "live-raid", Mode: 1, ChannelID: 23, ChannelType: ch.Type, MemberAccounts: map[uint16]string{5: "test-leader"}, Deadline: time.Now().Add(time.Minute), Configuration: raid.BattleConfiguration{PhaseLimitSeconds: []uint32{60}}, Participation: map[uint16]currentRaidParticipation{}}
	st := &runtimeRaidState{RaidKey: 1, LeaderID: 5, Started: true, Members: []runtimeRaidMemberState{{CharID: 5, GroupIndex: 1}}, Battle: b}
	s := &Service{raids: map[uint32]*runtimeRaidState{1: st}, options: options{currentClientVersion: "official-24.9"}}
	run := currentRaidParticipation{RunID: "current", DungeonID: 210, Session: actor, Generation: 3}
	hp := func() {
		t.Helper()
		if err := s.handleCurrentRaidMonsterHp(actor, uint16(dnfenum.CmdPacketRaidMonsterHp), []byte{0, 0, 0, 0, 1, 87, 0, 0, 0}); err != nil {
			t.Fatal(err)
		}
	}
	for _, bad := range []string{"generation", "session", "phase", "cleared", "departed", "solo", "expired"} {
		v := run
		switch bad {
		case "generation":
			v.Generation--
		case "session":
			v.Session = &gameSession{}
		case "phase":
			v.Phase++
		case "cleared":
			b.ClearedRuns = map[string]currentRaidClearedRun{"current": {}}
		case "departed":
			b.RunDepartures = map[string]map[uint16]bool{"current": {5: true}}
		case "solo":
			b.Single = true
		case "expired":
			b.Deadline = time.Now().Add(-time.Second)
		}
		b.Participation[5] = v
		hp()
		if b.ProgressVersion != 0 || len(b.RunMonsterStatus) != 0 {
			t.Fatalf("accepted a stale %s report", bad)
		}
		b.ClearedRuns = nil
		b.RunDepartures = nil
		b.Single = false
		b.Deadline = time.Now().Add(time.Minute)
	}
	b.Participation[5] = run
	cast := func(body []byte) {
		t.Helper()
		if err := s.handleCurrentRaidBuffSystem(actor, uint16(dnfenum.CmdPacketRaidBuffSystem), body); err != nil {
			t.Fatal(err)
		}
	}
	cast([]byte{raid.RaidBuffRestore, 1, 0, 9, 0})
	cast([]byte{raid.RaidBuffRestore, 2, 0, 5, 0})
	b.Deadline = time.Now().Add(-time.Second)
	old := b.Deadline
	cast([]byte{raid.RaidBuffIncreaseTime, 0, 0, 0, 0})
	if b.ProgressVersion != 0 || len(b.ActiveBuffs) != 0 || !b.Deadline.Equal(old) {
		t.Fatal("invalid cast changed raid state")
	}
	b.Deadline = time.Now().Add(time.Minute)
	hp()
	if b.ProgressVersion != 1 || len(b.RunMonsterStatus["current"].MonsterHPs) != 1 {
		t.Fatal("live report was not accepted")
	}
}
