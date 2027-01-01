package testbenefits

import (
	"context"
	"database/sql"
	"errors"

	"dnf90.local/gateway/internal/modules/dnf/repository"
)

// RedeliverCampaignRecipient shares the automatic delivery identity and rule
// lock. A paused or revised rule cannot continue an older confirmed batch.
func (s *Store) RedeliverCampaignRecipient(ctx context.Context, group repository.Group, id string, revision uint64, rec Recipient, project RewardProjector) (DeliveryReceipt, error) {
	return s.RedeliverCampaignRecipientCommitted(ctx, group, id, revision, rec, project, nil)
}

// RedeliverCampaignRecipientCommitted shares the same durable receipt path as
// ordinary campaign delivery. afterCommit runs only after the campaign lock and
// delivery transaction commits, and receives the receipt's actual character.
func (s *Store) RedeliverCampaignRecipientCommitted(ctx context.Context, group repository.Group, id string, revision uint64, rec Recipient, project RewardProjector, afterCommit func(context.Context, DeliveryReceipt)) (DeliveryReceipt, error) {
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return DeliveryReceipt{}, err
	}
	defer tx.Rollback()
	c, err := s.lockCampaign(ctx, tx, id)
	if err != nil {
		return DeliveryReceipt{}, err
	}
	if c.Revision != revision {
		return DeliveryReceipt{}, ErrRevision
	}
	if !c.Enabled || c.Deleted {
		return DeliveryReceipt{}, ErrCampaignDisabled
	}
	if c.Reward.AccountPremium() {
		// Recheck the registration selected by the scan while the rule is
		// share-locked. Never reinterpret a character timestamp as a signup.
		var actual string
		var created sql.NullTime
		err = tx.QueryRowContext(ctx, "SELECT account_id,created_at FROM "+s.prefix+" WHERE account_id=? LOCK IN SHARE MODE", rec.AccountID).Scan(&actual, &created)
		if errors.Is(err, sql.ErrNoRows) {
			return DeliveryReceipt{}, ErrRecipient
		}
		if err != nil {
			return DeliveryReceipt{}, err
		}
		if actual != rec.AccountID || !created.Valid || !created.Time.Equal(rec.CreatedAt) || !EligibleNewAccount(c, created.Time) {
			return DeliveryReceipt{}, ErrRecipient
		}
		receipt, err := DeliverAccountPremiumWithReceipt(ctx, group, c.Reward, actual, created.Time)
		if err != nil {
			return DeliveryReceipt{}, err
		}
		if err = tx.Commit(); err != nil {
			return DeliveryReceipt{}, err
		}
		if afterCommit != nil && receipt.PremiumRefreshAccountID != "" {
			afterCommit(ctx, receipt)
		}
		return receipt, nil
	}
	ch := repository.CharacterRecord{AccountID: rec.AccountID, CharacterID: rec.CharacterID, CreatedAt: rec.CreatedAt}
	if !EligibleNewCharacter(c, ch) {
		return DeliveryReceipt{}, ErrRecipient
	}
	receipt, err := DeliverProjectedWithReceipt(ctx, group, c.Reward, rec, project)
	if err != nil {
		return receipt, err
	}
	if err = tx.Commit(); err != nil {
		return DeliveryReceipt{}, err
	}
	if afterCommit != nil {
		afterCommit(ctx, receipt)
	}
	return receipt, nil
}
