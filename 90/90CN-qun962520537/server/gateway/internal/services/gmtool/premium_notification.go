package gmtool

import (
	"context"
	"strconv"
	"time"

	"dnf90.local/gateway/internal/modules/dnf/adminapi"
	"dnf90.local/gateway/internal/modules/dnf/repository"
	"dnf90.local/gateway/internal/modules/dnf/testbenefits"
)

func (s *Server) notifyBenefitReceiptAfterCommit(ctx context.Context, receipt testbenefits.DeliveryReceipt) {
	s.notifyBenefitReceiptsAfterCommit(ctx, []testbenefits.DeliveryReceipt{receipt})
}

// A contract belongs to the account. The character used for the grant may be
// offline, or absent entirely. Only newly committed grants carry this marker.
func (s *Server) notifyBenefitReceiptsAfterCommit(ctx context.Context, receipts []testbenefits.DeliveryReceipt) {
	if len(receipts) == 0 {
		return
	}
	var accounts []string
	seen := make(map[string]bool)
	for _, r := range receipts {
		id := r.PremiumRefreshAccountID
		if id != "" && !seen[id] {
			seen[id] = true
			accounts = append(accounts, id)
		}
	}
	if len(accounts) > 0 {
		s.notifyPremiumAccounts(ctx, accounts)
	}
	// The mailbox path ignores contract receipts and retains ordinary mail replay.
	_ = s.notifyMailboxReceipts(ctx, receipts)
}

// The game server reloads the current contract and applies the fatigue-limit
// difference under its character lock. A failed push never retries the grant.
// Character selection also performs the same refresh for offline recipients.
func (s *Server) notifyPremiumAccounts(ctx context.Context, accounts []string) {
	if s == nil || s.deps.Runtime == nil || s.deps.Repos == nil || len(accounts) == 0 {
		return
	}
	group, ok := s.deps.Repos()
	reader, available := group.Character.(repository.CharacterSummaryReader)
	if !ok || !available {
		s.logEvent("gm-premium-notification-deferred", "reason", "character-repository")
		return
	}
	ctx, cancel := context.WithTimeout(context.WithoutCancel(ctx), 3*time.Second)
	defer cancel()
	// Scanners and manual jobs commit at most 100 distinct accounts per page.
	roles, err := reader.SummariesForAccounts(ctx, accounts)
	if err != nil {
		s.logEvent("gm-premium-notification-deferred", "reason", "account-roles")
		return
	}
	if len(roles) == 0 {
		return
	}
	snapshot, err := s.deps.Runtime.OnlineSnapshot(ctx)
	if err != nil {
		s.logEvent("gm-premium-notification-deferred", "reason", "online-snapshot")
		return
	}
	// Match canonical decimal IDs exactly and let the game recheck the session
	// generation when executing the queued event, including channel changes.
	eligible := make(map[string]bool, len(roles))
	for _, role := range roles {
		eligible[role.CharacterID] = true
	}
	var queued, failed int
	for _, member := range snapshot.Members {
		if !eligible[strconv.FormatUint(uint64(member.CharacterID), 10)] {
			continue
		}
		reply, err := s.deps.Runtime.Call(ctx, adminapi.Request{Action: "notify_premium", CharacterID: member.CharacterID})
		if err != nil {
			failed++
		} else if reply.Online {
			queued++
		}
	}
	s.logEvent("gm-premium-notification", "accounts", len(accounts), "queued", queued, "failed", failed)
}
