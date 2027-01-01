package gmtool

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"time"

	"dnf90.local/gateway/internal/modules/dnf/repository"
	"dnf90.local/gateway/internal/modules/dnf/testbenefits"
)

// ScanNewCharacters is called by the independent GM worker. Cursor is merely
// progress, not delivery proof: permanent transactional receipts are authority.
// A restart can safely rescan; each completed pass revisits existing accounts
// because a new character need not belong to a newly registered account.
func (s *Server) ScanNewCharacters(ctx context.Context, cursor int64, limit int) (int64, error) {
	if cursor < 0 || limit < 1 || limit > 100 {
		return cursor, errors.New("invalid benefit scan range")
	}
	if s.deps.Benefits == nil {
		return cursor, errors.New("benefit store unavailable")
	}
	campaigns, err := s.deps.Benefits.Campaigns(ctx)
	if err != nil {
		return cursor, err
	}
	active := false
	for _, campaign := range campaigns {
		active = active || (campaign.Enabled && (campaign.AutoNewCharacters || campaign.AutoExistingCharacters))
	}
	if !active {
		return 0, nil
	}
	group, err := s.repositories()
	if err != nil {
		return cursor, err
	}
	var committed []testbenefits.DeliveryReceipt
	collect := func(_ context.Context, receipt testbenefits.DeliveryReceipt) {
		committed = append(committed, receipt)
	}
	defer func() { s.notifyBenefitReceiptsAfterCommit(ctx, committed) }()
	rows, err := s.db.QueryContext(ctx, "SELECT id,account_id,created_at FROM "+quoteIdentifier(s.cfg.Table)+" WHERE id>? ORDER BY id LIMIT ?", cursor, limit)
	if err != nil {
		return cursor, err
	}
	type account struct {
		id      int64
		key     string
		created sql.NullTime
	}
	var accounts []account
	for rows.Next() {
		var a account
		if err = rows.Scan(&a.id, &a.key, &a.created); err != nil {
			rows.Close()
			return cursor, err
		}
		accounts = append(accounts, a)
	}
	err = rows.Err()
	rows.Close()
	if err != nil {
		return cursor, err
	}
	premiumAccountRules := false
	for _, campaign := range campaigns {
		if campaign.Enabled && campaign.Reward.AccountPremium() {
			premiumAccountRules = true
			break
		}
	}
	var failures []error
	for _, a := range accounts {
		if err = ctx.Err(); err != nil {
			return cursor, errors.Join(append(failures, err)...)
		}
		characters, loadErr := group.Character.ListByAccount(ctx, a.key, repository.DefaultCharacterSlotLimit+1)
		if loadErr == nil && len(characters) > repository.DefaultCharacterSlotLimit {
			loadErr = errors.New("account character limit exceeded")
		}
		if loadErr != nil {
			failures = append(failures, fmt.Errorf("benefit scan account %d: %w", a.id, loadErr))
		} else {
			if premiumAccountRules {
				if err = s.deliverAccountPremiumCampaigns(ctx, group, campaigns, a.key, nullTime(a.created), collect); err != nil {
					failures = append(failures, err)
				}
			}
			for _, c := range characters {
				if c.AccountID != a.key {
					failures = append(failures, errors.New("benefit scan ownership mismatch"))
					continue
				}
				for _, campaign := range campaigns {
					if campaign.Reward.AccountPremium() {
						continue
					}
					if !testbenefits.EligibleNewCharacter(campaign, c) {
						continue
					}
					if err = s.deps.Benefits.DeliverCampaignToNewCharacterCommitted(ctx, group, campaign.ID, c, s.v1ProjectCampaignDelivery, collect); err != nil {
						failures = append(failures, err)
					}
				}
			}
		}
		if ctx.Err() != nil {
			return cursor, errors.Join(append(failures, ctx.Err())...)
		}
		// Failed accounts remain eligible and are retried on the next full pass.
		cursor = a.id
	}
	if len(accounts) < limit {
		cursor = 0
	}
	return cursor, errors.Join(failures...)
}

// deliverAccountPremiumCampaigns is the account-creation delivery pass shared by
// both scanners. It never needs a character: the launcher account row is the
// audience, and the durable rule receipt makes repeated passes idempotent.
func (s *Server) deliverAccountPremiumCampaigns(ctx context.Context, group repository.Group, campaigns []testbenefits.Campaign, accountID string, accountCreated time.Time, collect func(context.Context, testbenefits.DeliveryReceipt)) error {
	account, found, err := group.Account.Load(ctx, accountID)
	if err != nil {
		return err
	}
	if !found {
		// Not logged in yet: the delivery itself creates the game account row.
		account = repository.AccountRecord{AccountID: accountID}
	}
	var failures []error
	for _, campaign := range campaigns {
		if !campaign.Reward.AccountPremium() {
			continue
		}
		if !testbenefits.EligibleNewAccount(campaign, accountCreated) {
			continue
		}
		recipient := testbenefits.Recipient{AccountID: accountID, CreatedAt: accountCreated}
		receipt, e := testbenefits.PreviousDeliveryReceipt(account, campaign.Reward, recipient)
		if e != nil {
			failures = append(failures, e)
			continue
		}
		if testbenefits.PremiumDelivered(receipt) {
			continue
		}
		delivery, stop := context.WithTimeout(ctx, 4*time.Second)
		_, e = s.deps.Benefits.RedeliverCampaignRecipientCommitted(delivery, group, campaign.ID, campaign.Revision, recipient, nil, collect)
		stop()
		if e != nil {
			failures = append(failures, e)
		}
	}
	return errors.Join(failures...)
}
