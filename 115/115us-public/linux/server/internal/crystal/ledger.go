package crystal

import (
	"context"
	"fmt"
	"time"

	"dfolan/internal/inventory"
)

// Ledger direction values, fixed by the 0046 schema CHECK.
const (
	DirectionGrant = "grant"
	DirectionSpend = "spend"
)

// Ledger source values. The business caller owns the precise wording; these
// constants cover the five sources named by 02_晶体仓库规格.md §3.1 plus the
// placeholder used by callers that have not been migrated yet.
const (
	SourceUnspecified  = "unspecified"
	SourceDungeon      = "dungeon"       // 副本结算
	SourceDecomp       = "decomp"        // 分解返还
	SourceShop         = "shop"          // 商店兑换
	SourceMail         = "mail"          // 邮件（溢出/补偿投递）
	SourceMailClaim    = "mail-claim"    // 溢出邮件领取入包（与同 ref 的 spend 成对，净零）
	SourceActivity     = "activity"      // 活动发放
	SourceCompensation = "compensation"  // 人工补偿
	SourceGM           = "gm"            // GM 工具
	SourceReroll       = "reroll"        // CMD81 一期重铸扣费
	SourceRerollRefund = "reroll-refund" // 重铸落库失败时的退回
)

// LedgerEntry is one crystal_ledger row. Amount is always positive; Direction
// says which way it moved.
type LedgerEntry struct {
	AccountID int64
	Tier      string
	Template  uint32
	Direction string
	Amount    uint32
	Source    string
	WeekKey   string
	// Ref links the row to the delivery artifact when the crystals did not land
	// in the balance, e.g. "crystal-overflow-mail:<idempotency key>".
	Ref       string
	CreatedAt time.Time
}

// LedgerRecorder is handed to the account-material transaction: calling it
// inserts the row on that same transaction, so balance and ledger commit or
// roll back together.
type LedgerRecorder func(LedgerEntry)

// LedgerStore is the persistence surface the ledger needs. *database.Store
// implements it; a Store that does not is still usable, just without ledger
// rows (the ledger never blocks the balance change).
type LedgerStore interface {
	MutateAccountMaterialsWithLedger(ctx context.Context, account int64, apply func(inventory.AccountMaterials, LedgerRecorder) (inventory.AccountMaterials, error)) (inventory.AccountMaterials, error)
	AppendCrystalLedger(ctx context.Context, entries []LedgerEntry) error
}

// weekZone is fixed UTC+8: Asia/Shanghai has no DST, and a fixed zone keeps the
// week boundary stable without depending on the host tz database.
var weekZone = time.FixedZone("CST", 8*60*60)

// WeekKey returns the Monday date (YYYY-MM-DD) of t's natural week in UTC+8.
func WeekKey(t time.Time) string {
	local := t.In(weekZone)
	weekday := int(local.Weekday())
	if weekday == 0 {
		weekday = 7 // Sunday belongs to the week that started on Monday
	}
	monday := local.AddDate(0, 0, -(weekday - 1))
	return monday.Format("2006-01-02")
}

// DayKey returns t's natural day (YYYY-MM-DD) in UTC+8, the same zone the
// weekly and monthly shop-limit keys use. Observation tables store this key.
func DayKey(t time.Time) string {
	return t.In(weekZone).Format("2006-01-02")
}

// MonthKey returns t's natural month (YYYY-MM) in UTC+8.
func MonthKey(t time.Time) string {
	return t.In(weekZone).Format("2006-01")
}

// DayBounds returns the UTC [start, end) range covered by a DayKey. Callers that
// filter text timestamps (RFC3339 UTC) by day use these bounds instead of
// parsing the day in the host timezone.
func DayBounds(day string) (time.Time, time.Time, error) {
	local, err := time.ParseInLocation("2006-01-02", day, weekZone)
	if err != nil {
		return time.Time{}, time.Time{}, fmt.Errorf("crystal: invalid day key %q: %w", day, err)
	}
	start := local.UTC()
	return start, start.Add(24 * time.Hour), nil
}

// tierName maps the storage slot back to the t1..t4 tiers the ledger records.
func tierName(slot uint16) string {
	return fmt.Sprintf("t%d", slot-inventory.AccountMaterialSlotBase+1)
}

// EntryForTemplate builds one row for a colored-crystal template. ok=false means
// the template is not one of the four crystal slots, so callers that sweep mixed
// account materials can skip it without duplicating the slot table.
func EntryForTemplate(account int64, template uint32, direction string, amount uint32, source, ref string, at time.Time) (LedgerEntry, bool) {
	slot, err := crystalSlot(template)
	if err != nil || amount == 0 {
		return LedgerEntry{}, false
	}
	return LedgerEntry{
		AccountID: account,
		Tier:      tierName(slot),
		Template:  template,
		Direction: direction,
		Amount:    amount,
		Source:    source,
		WeekKey:   WeekKey(at),
		Ref:       ref,
		CreatedAt: at.UTC(),
	}, true
}

// ClaimTransferEntries returns the pair recorded when an overflow-mail crystal
// attachment moves into the account storage: the mail side spends and the bag
// side grants, both under the same ref. The pair nets to zero, so the identity
// Σgrant−Σspend == balance + unclaimed overflow mail is preserved. It is a
// transfer inside the economy, not new production.
func ClaimTransferEntries(account int64, template, amount uint32, mailID int64, at time.Time) []LedgerEntry {
	ref := fmt.Sprintf("crystal-overflow-mail:%d:claim", mailID)
	spend, ok := EntryForTemplate(account, template, DirectionSpend, amount, SourceMail, ref, at)
	if !ok {
		return nil
	}
	grant, _ := EntryForTemplate(account, template, DirectionGrant, amount, SourceMailClaim, ref, at)
	return []LedgerEntry{spend, grant}
}
