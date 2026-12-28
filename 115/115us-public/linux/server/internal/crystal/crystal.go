// Package crystal is the account-scoped colored-crystal service. It owns the
// four native crystal templates (black/white/red/blue, storage slots 363..366)
// and keeps every grant/spend inside one account-material transaction.
package crystal

import (
	"context"
	"errors"
	"fmt"
	"log"
	"time"

	"dfolan/internal/inventory"
)

const (
	// OverflowMailMaxAttachments 是原生系统邮件的附件上限（08 规格 §4.3）。
	OverflowMailMaxAttachments = 11
	// OverflowMailSender / OverflowMailBody 是溢出补发邮件的固定文案；
	// 过期判据由邮件附件自身的期限承载，文案必须写明「15 天内领取」。
	OverflowMailSender = "系统"
	OverflowMailBody   = "材料栏已满，超出部分已转邮件，请于 15 天内领取。"
)

var (
	// ErrInsufficient 余额不足：Spend 不做部分扣减，整笔拒绝。
	ErrInsufficient = errors.New("crystal balance insufficient")
	// ErrInvalidTemplate 不是账号库里的彩色晶体模板（3033~3036）。
	ErrInvalidTemplate = errors.New("not a colored crystal template")
	// ErrInvalidAmount 数量必须为正。
	ErrInvalidAmount = errors.New("crystal amount must be positive")
)

// Store 是服务依赖的持久化面：一次 Load/Mutate 必须在同一账号材料事务内完成。
// 由 *database.Store 实现（LoadAccountMaterials / MutateAccountMaterials）。
type Store interface {
	LoadAccountMaterials(ctx context.Context, account int64) (inventory.AccountMaterials, error)
	MutateAccountMaterials(ctx context.Context, account int64, apply func(inventory.AccountMaterials) (inventory.AccountMaterials, error)) (inventory.AccountMaterials, error)
}

// MailGrant 是一份溢出补发邮件的附件：模板与数量。
type MailGrant struct {
	Template uint32
	Amount   uint32
}

// OverflowMailer 是原生邮件发送的注入点。生产由 *database.Store 实现
// （SendCrystalOverflowMail），测试可注入记录/失败桩。
type OverflowMailer interface {
	SendCrystalOverflowMail(ctx context.Context, account, role int64, version, key string, grants []MailGrant) (int64, bool, error)
}

// Result 是单次 Grant/Spend 的结果。
type Result struct {
	Template uint32
	Slot     uint16
	// Stored 是本次真正写入账号库的数量；Overflow 是超过单槽上限、未写入的量。
	// Grant 不截断、不拆分、不丢弃：Overflow 原样返回，由调用方决定走邮件还是留原地。
	Stored   uint32
	Overflow uint32
	// Balance 是操作后该槽位的余额。
	Balance uint32
}

// Service 绑定一个 Store 与单槽上限（原生 1000）。
type Service struct {
	store    Store
	cap      uint32
	mailer   OverflowMailer
	prompter *Prompter
	now      func() time.Time
}

// SetMailer 注入原生邮件发送器；不注入时 GrantToRole 只返回 Overflow，不发邮件。
func (s *Service) SetMailer(m OverflowMailer) { s.mailer = m }

// SetPrompter 注入「晶体已满」提示的节流器。只做判定与状态记录，
// 上行提示协议（CMD429）落地前不发任何包。
func (s *Service) SetPrompter(p *Prompter) { s.prompter = p }

func New(store Store, stackCap uint32) (*Service, error) {
	if store == nil || stackCap == 0 {
		return nil, fmt.Errorf("crystal service requires a store and a positive stack cap")
	}
	return &Service{store: store, cap: stackCap, now: time.Now}, nil
}

// crystalSlot 只接受映射到 363..366 的模板；槽位表是 inventory 的唯一真源，
// 这里不复制 3033..3036 或 363..366 的映射。
func crystalSlot(template uint32) (uint16, error) {
	slot, ok := inventory.AccountMaterialSlot(template)
	if !ok || slot < inventory.AccountMaterialSlotBase || slot >= inventory.AccountMaterialSlotBase+4 {
		return 0, fmt.Errorf("%w: %d", ErrInvalidTemplate, template)
	}
	return slot, nil
}

// Grant 原子地给一个账号的晶体槽增加 amount。超过单槽上限的部分不写入、不拆分，
// 以 Overflow 返回；本方法不实现邮件/留原地的后续处理。
// 来源未知的调用方请改用 GrantFrom，让 crystal_ledger.source 有意义。
func (s *Service) Grant(ctx context.Context, account int64, template, amount uint32) (Result, error) {
	return s.GrantFrom(ctx, account, template, amount, SourceUnspecified)
}

// GrantFrom 与 Grant 相同，但把业务来源写进 crystal_ledger。入账与流水在
// 同一个账号材料事务里提交；余额失败时两边一起回滚，流水追加失败只记日志。
func (s *Service) GrantFrom(ctx context.Context, account int64, template, amount uint32, source string) (Result, error) {
	if amount == 0 {
		return Result{}, ErrInvalidAmount
	}
	slot, err := crystalSlot(template)
	if err != nil {
		return Result{}, err
	}
	result := Result{Template: template, Slot: slot}
	mutate := func(m inventory.AccountMaterials, record LedgerRecorder) (inventory.AccountMaterials, error) {
		current := m.Counts[slot]
		room := uint32(0)
		if current < s.cap {
			room = s.cap - current
		}
		stored := amount
		if stored > room {
			stored = room
		}
		result.Stored = stored
		result.Overflow = amount - stored
		result.Balance = current + stored
		if stored == 0 {
			// 已满：不写库，但仍返回真实余额与溢出量。
			return m, nil
		}
		next, _, e := m.Add(template, stored)
		if e != nil {
			return m, e
		}
		if record != nil {
			record(s.ledgerEntry(account, slot, template, DirectionGrant, stored, source, ""))
		}
		return next, nil
	}
	if ledgerStore, ok := s.store.(LedgerStore); ok {
		_, err = ledgerStore.MutateAccountMaterialsWithLedger(ctx, account, mutate)
	} else {
		_, err = s.store.MutateAccountMaterials(ctx, account, func(m inventory.AccountMaterials) (inventory.AccountMaterials, error) {
			return mutate(m, nil)
		})
	}
	if err != nil {
		return Result{}, err
	}
	if result.Overflow > 0 {
		s.promptFull(account, source)
	}
	return result, nil
}

// GrantToRole 在 Grant 的事务提交之后，把未入账的 Overflow 按单槽上限拆成
// 多份附件，只发给触发角色（晶体账号级、邮件角色级）。邮件失败只记日志，
// 不回滚已入账的晶体、也不改变 Balance/Overflow 结果。
func (s *Service) GrantToRole(ctx context.Context, account, role int64, version, key string, template, amount uint32) (Result, error) {
	return s.GrantToRoleFrom(ctx, account, role, version, key, template, amount, SourceUnspecified)
}

// GrantToRoleFrom 与 GrantToRole 相同，可指定业务来源；溢出补发成功时额外
// 记一条 source=mail 的流水，ref 指向邮件幂等键，便于追溯这部分晶体去了哪封邮件。
func (s *Service) GrantToRoleFrom(ctx context.Context, account, role int64, version, key string, template, amount uint32, source string) (Result, error) {
	result, err := s.GrantFrom(ctx, account, template, amount, source)
	if err != nil {
		return Result{}, err
	}
	if result.Overflow == 0 || s.mailer == nil {
		return result, nil
	}
	amounts, splitErr := splitOverflow(result.Overflow, s.cap)
	if splitErr != nil {
		log.Printf("crystal_overflow_mail_split_failed account=%d role=%d template=%d overflow=%d: %v",
			account, role, template, result.Overflow, splitErr)
		return result, nil
	}
	grants := make([]MailGrant, 0, len(amounts))
	for _, amount := range amounts {
		grants = append(grants, MailGrant{Template: template, Amount: amount})
	}
	mailID, applied, mailErr := s.mailer.SendCrystalOverflowMail(ctx, account, role, version, key, grants)
	if mailErr != nil {
		log.Printf("crystal_overflow_mail_failed account=%d role=%d template=%d overflow=%d: %v",
			account, role, template, result.Overflow, mailErr)
		return result, nil
	}
	// 重放（applied=false）时首轮已记过流水，不再重复追加。
	if !applied {
		return result, nil
	}
	if ledgerStore, ok := s.store.(LedgerStore); ok {
		entry := s.ledgerEntry(account, result.Slot, template, DirectionGrant, result.Overflow, SourceMail,
			fmt.Sprintf("crystal-overflow-mail:%d:%s", mailID, key))
		if e := ledgerStore.AppendCrystalLedger(ctx, []LedgerEntry{entry}); e != nil {
			log.Printf("crystal_ledger_write_failed account=%d template=%d direction=%s amount=%d source=%s ref=%s: %v",
				entry.AccountID, entry.Template, entry.Direction, entry.Amount, entry.Source, entry.Ref, e)
		}
	}
	return result, nil
}

// splitOverflow 把溢出量按单槽上限切分，任何一份都不超过 cap（领取侧会拒绝超限附件）。
// 超出原生邮件附件上限时返回错误，由调用方记日志并保留余额（不回滚、不丢已入账量）。
func splitOverflow(overflow, cap uint32) ([]uint32, error) {
	if overflow == 0 {
		return nil, nil
	}
	if cap == 0 {
		return nil, fmt.Errorf("crystal stack cap must be positive")
	}
	parts := int((overflow-1)/cap) + 1
	if parts > OverflowMailMaxAttachments {
		return nil, fmt.Errorf("overflow %d needs %d attachments, max %d", overflow, parts, OverflowMailMaxAttachments)
	}
	out := make([]uint32, 0, parts)
	for overflow > 0 {
		amount := overflow
		if amount > cap {
			amount = cap
		}
		out = append(out, amount)
		overflow -= amount
	}
	return out, nil
}

// Spend 原子地扣减一个账号的晶体槽。余额不足直接返回 ErrInsufficient，
// 事务内不做任何部分扣减。来源未知的调用方请改用 SpendFrom。
func (s *Service) Spend(ctx context.Context, account int64, template, amount uint32) (Result, error) {
	return s.SpendFrom(ctx, account, template, amount, SourceUnspecified)
}

// SpendFrom 与 Spend 相同，但把业务来源写进 crystal_ledger；扣减与流水
// 在同一个账号材料事务里提交。
func (s *Service) SpendFrom(ctx context.Context, account int64, template, amount uint32, source string) (Result, error) {
	if amount == 0 {
		return Result{}, ErrInvalidAmount
	}
	slot, err := crystalSlot(template)
	if err != nil {
		return Result{}, err
	}
	var balance uint32
	mutate := func(m inventory.AccountMaterials, record LedgerRecorder) (inventory.AccountMaterials, error) {
		current := m.Counts[slot]
		if current < amount {
			return m, fmt.Errorf("%w: template %d has %d, need %d", ErrInsufficient, template, current, amount)
		}
		next, _, e := m.Spend(template, amount)
		if e != nil {
			return m, e
		}
		balance = current - amount
		if record != nil {
			record(s.ledgerEntry(account, slot, template, DirectionSpend, amount, source, ""))
		}
		return next, nil
	}
	if ledgerStore, ok := s.store.(LedgerStore); ok {
		_, err = ledgerStore.MutateAccountMaterialsWithLedger(ctx, account, mutate)
	} else {
		_, err = s.store.MutateAccountMaterials(ctx, account, func(m inventory.AccountMaterials) (inventory.AccountMaterials, error) {
			return mutate(m, nil)
		})
	}
	if err != nil {
		return Result{}, err
	}
	return Result{Template: template, Slot: slot, Stored: amount, Balance: balance}, nil
}

// ledgerEntry builds one row; the caller decides whether it goes through the
// transaction recorder (balance moves) or AppendCrystalLedger (mail branch).
func (s *Service) ledgerEntry(account int64, slot uint16, template uint32, direction string, amount uint32, source, ref string) LedgerEntry {
	now := time.Now()
	if s.now != nil {
		now = s.now()
	}
	return LedgerEntry{
		AccountID: account,
		Tier:      tierName(slot),
		Template:  template,
		Direction: direction,
		Amount:    amount,
		Source:    source,
		WeekKey:   WeekKey(now),
		Ref:       ref,
		CreatedAt: now.UTC(),
	}
}

// promptFull only records the throttled decision. The system/chat packet
// (CMD429 uplink contract) is deliberately not implemented yet.
func (s *Service) promptFull(account int64, source string) {
	if s.prompter == nil || !s.prompter.Allow(account) {
		return
	}
	log.Printf("crystal_full_prompt scene=%s account=%d", source, account)
}

// Balance 返回四色晶体的账号库余额（键为模板号）。
func (s *Service) Balance(ctx context.Context, account int64) (map[uint32]uint32, error) {
	m, err := s.store.LoadAccountMaterials(ctx, account)
	if err != nil {
		return nil, err
	}
	out := make(map[uint32]uint32, 4)
	for slot := uint16(inventory.AccountMaterialSlotBase); slot < inventory.AccountMaterialSlotBase+4; slot++ {
		template, ok := inventory.StorageRowTemplate(slot)
		if !ok {
			continue
		}
		out[template] = m.Counts[slot]
	}
	return out, nil
}
