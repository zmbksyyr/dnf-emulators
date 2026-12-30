package gmtool

import (
	"context"
	"database/sql"
	"errors"
	"sort"
	"time"

	"dnf90.local/gateway/internal/diagnostics"
	"dnf90.local/gateway/internal/modules/dnf/repository"
	"dnf90.local/gateway/internal/modules/dnf/testbenefits"
)

// Account is the last completed account unless Character is nonempty, in
// which case Character/Campaign identify the last attempted delivery within it.
// Cursor state is disposable; only transactional receipts prove delivery.
type benefitScanPosition struct {
	Account   int64  `json:"account"`
	Character string `json:"character,omitempty"`
	Campaign  string `json:"campaign,omitempty"`
}

type benefitScanResult struct {
	Position  benefitScanPosition `json:"position"`
	Retry     bool                `json:"retry"`
	Done      bool                `json:"done"`
	Checked   int                 `json:"checked"`
	Delivered int                 `json:"delivered"`
	Received  int                 `json:"received"`
	Failed    int                 `json:"failed"`
	Blocked   []benefitScanBlock  `json:"blocked,omitempty"`
}
type benefitScanBlock struct {
	CampaignID string `json:"campaignId"`
	Message    string `json:"message"`
}

func (s *Server) scanBenefitDeliveries(ctx context.Context, position benefitScanPosition) (benefitScanPosition, error) {
	out, err := s.scanBenefitPage(ctx, position)
	return out.Position, err
}

func (s *Server) scanBenefitPage(ctx context.Context, position benefitScanPosition) (out benefitScanResult, resultErr error) {
	defer func() { out.Position = position; out.Retry = resultErr != nil }()
	if s.deps.Benefits == nil {
		return out, errors.New("benefit store unavailable")
	}
	campaigns, err := s.deps.Benefits.Campaigns(ctx)
	if err != nil {
		return out, err
	}
	sort.Slice(campaigns, func(i, j int) bool { return campaigns[i].ID < campaigns[j].ID })
	active := false
	blocked := map[string]bool{}
	for i, c := range campaigns {
		active = active || (c.Enabled && (c.AutoExistingCharacters || c.AutoNewCharacters))
		if c.Enabled && (c.AutoExistingCharacters || c.AutoNewCharacters) && c.Reward.PVFChecksum != "" && c.Reward.PVFChecksum != s.v1PVFChecksum() {
			updated, e := s.reconcileCampaignPVF(ctx, c)
			if e == nil {
				campaigns[i] = updated
			} else {
				blocked[c.ID] = true
				out.Blocked = append(out.Blocked, benefitScanBlock{c.ID, "物品版本待核对，未发放对象保留待发"})
				diagnostics.Log(s.cfg.Logger, ctx, "benefit-pvf-review-required", e, "campaign_id", c.ID)
			}
		}
	}
	if !active {
		position = benefitScanPosition{}
		out.Done = true
		return out, nil
	}
	group, err := s.repositories()
	if err != nil {
		return out, err
	}
	var committed []testbenefits.DeliveryReceipt
	collect := func(_ context.Context, receipt testbenefits.DeliveryReceipt) {
		committed = append(committed, receipt)
	}
	defer func() { s.notifyBenefitReceiptsAfterCommit(ctx, committed) }()
	op := ">"
	if position.Character != "" {
		op = ">="
	}
	rows, err := diagnostics.Query(ctx, s.db, "scan.registration", "SELECT id,account_id,created_at FROM "+quoteIdentifier(s.cfg.Table)+" WHERE id"+op+"? ORDER BY id LIMIT 5", position.Account)
	if err != nil {
		return out, err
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
			return out, err
		}
		accounts = append(accounts, a)
	}
	err = rows.Err()
	rows.Close()
	if err != nil {
		return out, err
	}
	premiumAccountRules := false
	for _, c := range campaigns {
		if c.Enabled && !blocked[c.ID] && c.Reward.AccountPremium() {
			premiumAccountRules = true
			break
		}
	}
	var failures []error
	attempts := 0
	for _, a := range accounts {
		if err = ctx.Err(); err != nil {
			return out, errors.Join(append(failures, err)...)
		}
		characters, e := testbenefits.CharactersForAccount(ctx, group, a.key)
		if e != nil {
			out.Failed++
			failures = append(failures, e)
			position = benefitScanPosition{Account: a.id}
			continue
		}
		if len(characters) == 0 && !premiumAccountRules {
			position = benefitScanPosition{Account: a.id}
			continue
		}
		account, found, loadErr := group.Account.Load(ctx, a.key)
		if loadErr != nil {
			out.Failed++
			failures = append(failures, loadErr)
			position = benefitScanPosition{Account: a.id}
			continue
		}
		if !found {
			if len(characters) != 0 {
				// A character without its account row is inconsistent data; keep the
				// existing retry/failure behaviour for that case.
				out.Failed++
				failures = append(failures, errors.New("benefit account unavailable"))
				position = benefitScanPosition{Account: a.id}
				continue
			}
			// A launcher-registered account that never logged in has no game
			// account row yet. The black diamond account path below creates it
			// (same INSERT bootstrap the game server uses on login); other rule
			// types still need a role and are skipped.
			account = repository.AccountRecord{AccountID: a.key}
			if !premiumAccountRules {
				position = benefitScanPosition{Account: a.id}
				continue
			}
		}
		accountSent := map[string]bool{}
		accountCreated := nullTime(a.created)
		// Black diamond is an account-shared premium contract. Deliver it once
		// per registered account, before (and independent of) character
		// enumeration, so a brand-new account receives it even before its first
		// role is created. Receipts make repeated sweeps idempotent.
		for _, c := range campaigns {
			if !c.Reward.AccountPremium() || blocked[c.ID] {
				continue
			}
			// A page resuming inside the character list already handled the
			// registration once. A failed attempt belongs to the next sweep.
			if a.id == position.Account && position.Character != "" {
				continue
			}
			if !testbenefits.EligibleNewAccount(c, accountCreated) {
				continue
			}
			recipient := testbenefits.Recipient{AccountID: a.key, CreatedAt: accountCreated}
			receipt, receiptErr := testbenefits.PreviousDeliveryReceipt(account, c.Reward, recipient)
			if receiptErr != nil {
				out.Checked++
				out.Failed++
				failures = append(failures, receiptErr)
				if s.cfg.Logger != nil {
					diagnostics.Log(s.cfg.Logger, ctx, "benefit-account-premium-receipt-error", receiptErr, "account_cursor", a.id, "campaign_id", c.ID)
				}
				continue
			}
			if testbenefits.PremiumDelivered(receipt) {
				out.Checked++
				out.Received++
				accountSent[c.ID] = true
				continue
			}
			if attempts >= 10 {
				return out, errors.Join(failures...)
			}
			if deadline, ok := ctx.Deadline(); ok && time.Until(deadline) < 4*time.Second {
				return out, errors.Join(failures...)
			}
			delivery, stop := context.WithTimeout(ctx, 4*time.Second)
			_, deliveryErr := s.deps.Benefits.RedeliverCampaignRecipientCommitted(delivery, group, c.ID, c.Revision, recipient, nil, collect)
			stop()
			attempts++
			out.Checked++
			if deliveryErr != nil {
				out.Failed++
				failures = append(failures, deliveryErr)
				if s.cfg.Logger != nil {
					diagnostics.Log(s.cfg.Logger, ctx, "benefit-account-premium-retry", deliveryErr, "account_cursor", a.id, "campaign_id", c.ID)
				}
			} else {
				out.Delivered++
				accountSent[c.ID] = true
			}
		}
		if len(characters) == 0 {
			position = benefitScanPosition{Account: a.id}
			continue
		}
		for _, ch := range characters {
			for _, c := range campaigns {
				if c.Reward.AccountPremium() {
					// Account-scope black diamond never uses a mailbox owner.
					continue
				}
				if a.id == position.Account && position.Character != "" && (ch.CharacterID < position.Character || (ch.CharacterID == position.Character && c.ID <= position.Campaign)) {
					continue
				}
				if !testbenefits.EligibleNewCharacter(c, ch) {
					continue
				}
				if blocked[c.ID] {
					continue
				}
				// Check receipts before entering expensive locking transactions. The write
				// path repeats this check under its original account lock.
				if accountSent[c.ID] {
					continue
				}
				receipt, e := testbenefits.PreviousDeliveryReceipt(account, c.Reward, testbenefits.Recipient{AccountID: ch.AccountID, CharacterID: ch.CharacterID, CreatedAt: ch.CreatedAt})
				if e == nil && receipt.MailID != "" {
					out.Checked++
					out.Received++
					position = benefitScanPosition{Account: a.id, Character: ch.CharacterID, Campaign: c.ID}
					if c.Reward.Scope.Effective() == testbenefits.ScopeAccount {
						accountSent[c.ID] = true
					}
					continue
				}
				if attempts >= 10 {
					return out, errors.Join(failures...)
				}
				if deadline, ok := ctx.Deadline(); ok && time.Until(deadline) < 4*time.Second {
					return out, errors.Join(failures...)
				}
				if e == nil {
					delivery, stop := context.WithTimeout(ctx, 4*time.Second)
					e = s.deps.Benefits.DeliverCampaignToNewCharacterCommitted(delivery, group, c.ID, ch, s.v1ProjectCampaignDelivery, collect)
					stop()
				}
				attempts++
				out.Checked++
				position = benefitScanPosition{Account: a.id, Character: ch.CharacterID, Campaign: c.ID}
				if e != nil {
					out.Failed++
					failures = append(failures, e)
					if s.cfg.Logger != nil {
						diagnostics.Log(s.cfg.Logger, ctx, "benefit-delivery-retry", e, "account_cursor", a.id, "character_id", ch.CharacterID, "campaign_id", c.ID)
					}
				} else {
					out.Delivered++
					if c.Reward.Scope.Effective() == testbenefits.ScopeAccount {
						accountSent[c.ID] = true
					}
				}
			}
		}
		position = benefitScanPosition{Account: a.id}
	}
	if len(accounts) < 5 {
		position = benefitScanPosition{}
		out.Done = true
	}
	return out, errors.Join(failures...)
}
