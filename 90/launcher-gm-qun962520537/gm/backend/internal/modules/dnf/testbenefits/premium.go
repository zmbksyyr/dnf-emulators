package testbenefits

import (
	"context"
	"encoding/hex"
	"encoding/json"
	"errors"
	"strconv"
	"strings"
	"time"

	"dnf90.local/gateway/internal/modules/dnf/premium"
	"dnf90.local/gateway/internal/modules/dnf/repository"
)

// ErrPremiumAccountScope means a black diamond delivery was requested for a
// rule whose audience is per character instead of per account.
var ErrPremiumAccountScope = errors.New("黑钻账号级发放需要每账号一次的福利规则")

// Only account-wide contracts follow registration time. Account mail and
// currency rules still require a recipient character.
func (j Job) AccountPremium() bool {
	return j.PremiumDays > 0 && j.Scope.Effective() == ScopeAccount
}

// EligibleNewAccount is the account-creation counterpart of
// EligibleNewCharacter. A black diamond reward is account-shared, so its
// audience must follow the registration row created by the launcher, not the
// first role of that account.
func EligibleNewAccount(c Campaign, accountCreated time.Time) bool {
	if c.Deleted || !c.Enabled || c.FirstEnabledAt.IsZero() || accountCreated.IsZero() {
		return false
	}
	through := c.ExistingThrough
	if through.IsZero() {
		through = c.FirstEnabledAt
	}
	if c.AutoExistingCharacters && !accountCreated.After(through) {
		return true
	}
	return c.AutoNewCharacters && !accountCreated.Before(c.FirstEnabledAt)
}

// premiumRequestID is deterministic per rule and grant target. GrantAdminContract
// stores a durable receipt under this id, so a crash between the premium write
// and the rule receipt write cannot extend the contract a second time.
func premiumRequestID(job Job, recipient Recipient) string {
	if job.Scope.Effective() == ScopeAccount {
		return "benefit-black-diamond:" + deliveryID(job)
	}
	return "benefit-black-diamond:" + deliveryID(job) + ":" + recipient.CharacterID
}

// premiumReceiptMailID keeps every existing "delivered" check working without a
// real mailbox row. The prefix makes it clear this is not a mail id.
func premiumReceiptMailID(expireAt int64) string {
	return premiumReceiptPrefix + strconv.FormatInt(expireAt, 10)
}

func premiumReceipt(grant premium.AdminGrantResult, recipient Recipient, days int64, at time.Time) DeliveryReceipt {
	r := DeliveryReceipt{
		MailID:          premiumReceiptMailID(grant.ExpireAt),
		PremiumDays:     days,
		PremiumExpireAt: grant.ExpireAt,
		GrantedAt:       at,
		CharacterID:     recipient.CharacterID,
		CreatedAt:       recipient.CreatedAt,
	}
	if !grant.Replayed {
		r.PremiumRefreshAccountID = recipient.AccountID
	}
	return r
}

// grantCharacterPremium grants one per-character black diamond rule inside the
// caller's mailbox/account transaction. No mail row is created. It returns the
// updated account snapshot so the caller's receipt write also works on stores
// without a key-level metadata writer.
func grantCharacterPremium(
	ctx context.Context,
	accounts repository.AccountRepository,
	account repository.AccountRecord,
	recipient Recipient,
	job Job,
	at time.Time,
) (DeliveryReceipt, repository.AccountRecord, error) {
	next := repository.CloneAccount(account)
	// Account-scope rules always use the account-wide grant contract, even when
	// this helper is entered through the per-character preview/run path. That
	// keeps one deterministic request id tied to one receipt fingerprint
	// ("@account") no matter which delivery path wins.
	var grant premium.AdminGrantResult
	var err error
	if job.Scope.Effective() == ScopeAccount {
		grant, err = premium.GrantAdminAccountContract(&next, premium.TypeBlackDiamond, job.PremiumDays, premiumRequestID(job, recipient), at)
	} else {
		grant, err = premium.GrantAdminContract(&next, recipient.CharacterID, premium.TypeBlackDiamond, job.PremiumDays, premiumRequestID(job, recipient), at)
	}
	if err != nil {
		return DeliveryReceipt{}, account, err
	}
	if !grant.Replayed {
		for key, value := range next.Metadata {
			if account.Metadata[key] == value {
				continue
			}
			if err = repository.SaveAccountMetadataEntry(ctx, accounts, next, key, value, at); err != nil {
				return DeliveryReceipt{}, account, err
			}
		}
	}
	return premiumReceipt(grant, recipient, job.PremiumDays, at), next, nil
}

// DeliverAccountPremiumWithReceipt grants an account-scope black diamond rule
// once per registered account, even when that account has no character yet.
//
// The launcher registration row (dnf90_web_accounts) exists before the game
// account row (dnf_accounts). The game server creates that row on first login;
// we create it here if still absent, using the same "active" definition and
// bootstrap metadata the game server itself uses, so a later login simply loads
// it. Grant and rule receipt commit in one account transaction; the premium
// request receipt inside GrantAdminAccountContract is a second durable guard.
func DeliverAccountPremiumWithReceipt(ctx context.Context, group repository.Group, job Job, accountID string, accountCreated time.Time) (DeliveryReceipt, error) {
	if err := job.Validate(); err != nil {
		return DeliveryReceipt{}, err
	}
	if job.PremiumDays <= 0 || job.Scope.Effective() != ScopeAccount {
		return DeliveryReceipt{}, ErrPremiumAccountScope
	}
	accountID = strings.TrimSpace(accountID)
	if accountID == "" {
		return DeliveryReceipt{}, errors.New("账号不存在")
	}
	if len(job.ID) != 32 {
		return DeliveryReceipt{}, errors.New("invalid campaign id")
	}
	if _, err := hex.DecodeString(job.ID); err != nil {
		return DeliveryReceipt{}, err
	}
	if group.Account == nil {
		return DeliveryReceipt{}, repository.ErrAccountMetadataUnavailable
	}
	recipient := Recipient{AccountID: accountID, CreatedAt: accountCreated}
	if _, found, loadErr := group.Account.Load(ctx, accountID); loadErr != nil {
		return DeliveryReceipt{}, loadErr
	} else if !found {
		now := time.Now().UTC()
		if _, err := repository.CreateAccountIfAbsent(ctx, group.Account, repository.AccountRecord{
			AccountID: accountID,
			State:     "active",
			// Mirrors the game server's own on-demand bootstrap (dnfbridge), so
			// operators can tell this row was created by the benefit worker.
			Metadata: map[string]string{
				"source":                          "dnfbridge",
				"account_record_bootstrap":        "true",
				"account_record_bootstrap_source": "gm_benefit_black_diamond",
			},
			CreatedAt: accountCreated,
			UpdatedAt: now,
		}); err != nil {
			return DeliveryReceipt{}, err
		}
	}
	uow, ok := group.Account.(repository.AccountManagementUnitOfWork)
	if !ok {
		return DeliveryReceipt{}, repository.ErrAccountCreationUnavailable
	}
	key, prefix := receiptIdentity(job, recipient)
	var result DeliveryReceipt
	at := time.Now().UTC().Truncate(time.Second)
	err := uow.WithinAccountManagement(ctx, accountID, func(accounts repository.AccountRepository, _ repository.ManagementReceiptStore) error {
		current, found, loadErr := accounts.Load(ctx, accountID)
		if loadErr != nil {
			return loadErr
		}
		if !found {
			return errors.New("账号不存在")
		}
		if current.Metadata[key] != "" {
			result, loadErr = PreviousDeliveryReceipt(current, job, recipient)
			return loadErr
		}
		next := repository.CloneAccount(current)
		grant, grantErr := premium.GrantAdminAccountContract(&next, premium.TypeBlackDiamond, job.PremiumDays, premiumRequestID(job, recipient), at)
		if grantErr != nil {
			return grantErr
		}
		if !grant.Replayed {
			for field, value := range next.Metadata {
				if current.Metadata[field] == value {
					continue
				}
				if saveErr := repository.SaveAccountMetadataEntry(ctx, accounts, next, field, value, at); saveErr != nil {
					return saveErr
				}
			}
		}
		result = premiumReceipt(grant, recipient, job.PremiumDays, at)
		raw, marshalErr := json.Marshal(result)
		if marshalErr != nil {
			return marshalErr
		}
		return repository.SaveAccountMetadataEntry(ctx, accounts, next, key, prefix+string(raw), at)
	})
	if err != nil {
		return DeliveryReceipt{}, err
	}
	return result, nil
}

// PremiumDelivered reports whether a receipt proves a black diamond grant. The
// synthetic mail id is the compatibility marker used by every recipient view.
func PremiumDelivered(receipt DeliveryReceipt) bool {
	return receipt.PremiumExpireAt > 0 && receipt.MailID != ""
}
