package dnfbridge

import (
	"fmt"
	"time"
)

// NOTI599 operates only on the receiving client's movie controller. Fixed
// v157's complete handler and common NOTI tail read no body. The native prompt
// callback can later send 659/1; merely sending this prompt is not completion.
func (s *Service) sendCurrentRaidMovieSkipPrompt(session *gameSession, op uint16) error {
	o := &session.raidProjection
	o.mu.Lock()
	defer o.mu.Unlock()
	if o.failed {
		return fmt.Errorf("raid movie transport previously failed")
	}
	// Successful and failed runs both require the delivered result belonging
	// to this exact character and connection. Capture the expected target, then
	// re-read live ownership *after* the repository call, immediately before IO.
	identity := o.resultIdentity
	if !o.resultSent || identity.InstanceID == "" || identity.CharID != session.selectedCharacterID || identity.Generation != session.characterGeneration || session.loginRevoked.Load() {
		return s.sendRaidCommandFailure(session, op)
	}
	s.raidMu.Lock()
	live := s.runtimeRaidByMemberLocked(identity.CharID)
	var target currentRaidMoviePromptTarget
	if live != nil && live.Started && live.Battle != nil && live.Battle.InstanceID == identity.InstanceID && live.Battle.Phase == identity.Phase {
		target = currentRaidMoviePromptTarget{raidKey: live.RaidKey, instanceID: identity.InstanceID, phase: identity.Phase, failed: live.Battle.TimedOut}
	}
	s.raidMu.Unlock()
	if target.instanceID == "" {
		return s.sendRaidCommandFailure(session, op)
	}
	viewer, authenticated := s.currentRaidViewerIdentity(session)
	if !authenticated || viewer.bound.character != identity.CharID || viewer.bound.generation != identity.Generation {
		return s.sendRaidCommandFailure(session, op)
	}
	mode, valid := s.currentRaidMoviePromptMode(viewer, target)
	if !valid {
		return s.sendRaidCommandFailure(session, op)
	}
	if o.movieIdentity != identity {
		o.movieIdentity, o.moviePromptSent, o.movieCompleted = identity, false, false
		o.moviePromptAt = time.Time{}
	}
	packets := []currentAntonRewardPacket{{opcode: op, class: 1, body: []byte{1}}}
	now := s.currentRaidFailurePresentationNow()
	// NOTI599's native movie prompt silently does nothing until its movie
	// window exists. Success or failure input can arrive before it is ready;
	// a successful socket write is not a client completion receipt. Allow a
	// bounded retry on later input. Only the actual completion request may
	// release the movie stage; retries do not create reward eligibility.
	retry := o.moviePromptSent && !now.Before(o.moviePromptAt.Add(time.Second))
	prompt := !o.movieCompleted && (!o.moviePromptSent || retry)
	if prompt {
		packets = append(packets, currentAntonRewardPacket{opcode: 599})
	}
	for _, packet := range packets {
		if err := s.sendGameUpperRawClassCodec(session, packet.opcode, packet.body, packet.class, true); err != nil {
			// A partially written frame cannot be retried on this stream. A new
			// connection has its own prompt state and may request it afresh.
			o.failed = true
			if session.conn != nil {
				_ = session.conn.Close()
			}
			return err
		}
		if packet.opcode == 599 {
			o.moviePromptSent = true
			o.moviePromptAt = now
		}
	}
	if prompt {
		s.logInfo("dnfbridge raid movie stage", "kind", "game-raid-movie-stage", "char_id", identity.CharID, "instance_id", identity.InstanceID, "mode", mode, "phase", identity.Phase, "stage", 0, "prompt_written", true)
	}
	return nil
}

type currentRaidMoviePromptTarget struct {
	raidKey    uint32
	instanceID string
	phase      byte
	failed     bool
}

// No deep copy of participating runtimes, card plans, or reward flow is
// needed for a prompt. All reads of the live aggregate stay under raidMu.
func (s *Service) currentRaidMoviePromptMode(viewer currentRaidViewer, target currentRaidMoviePromptTarget) (byte, bool) {
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	if !viewer.current(s) || viewer.bound.session.loginRevoked.Load() {
		return 0, false
	}
	live := s.runtimeRaidByMemberLocked(viewer.bound.character)
	if live == nil || !live.Started || live.RaidKey != target.raidKey || live.Battle == nil {
		return 0, false
	}
	b := live.Battle
	if b.InstanceID != target.instanceID || b.Phase != target.phase || b.TimedOut != target.failed || b.TimedOut == b.PhaseCompleted ||
		b.ChannelID != viewer.channelID || b.ChannelType != viewer.channelType || b.MemberAccounts[viewer.bound.character] != viewer.account {
		return 0, false
	}
	if !target.failed {
		if (b.Single || b.Phase != 0) && !s.currentAntonFinalWeeklyCommittedLocked(*live) {
			return 0, false
		}
		result, err := prepareCurrentAntonResultProjection(*live, 0)
		if err != nil || result.Failed {
			return 0, false
		}
	}
	return b.Mode, true
}
