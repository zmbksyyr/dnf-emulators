package loot

import (
	"dfolan/internal/affix"
	"dfolan/internal/catalog"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"hash/fnv"
	"log"
	"sync"
)

type Service struct {
	// Explicit candidate policy: only auto-opened training rewards may mail
	// ordinary bag overflow. Other reward paths retain their existing rules.
	BoostAutoOverflowMail bool
	BlackPurgatory        *BlackPurgatoryRewards
	BleedingMine          *BleedingMineRewards
	Currency              *OdysseyCurrency
	Catalog               catalog.LootCatalog
	DropCatalog           catalog.LootCatalog
	Rules                 Rules
	BagRules              inventory.BagRules
	Tables                Tables
	Equipment             *inventory.EquipmentCatalog
	CardPolicy            *CardRules
	// Boxes 保存已导出的袖珍罐奖励与进度规则。
	Boxes *BoxCatalog
	// ChapterDrop 是章节最终领主的章节盒掉落（手册 P3 子项 3）。默认整表
	// enabled=false，禁用行连掷骰种子都不消耗；由 profile 显式开启。
	ChapterDrop *OdysseyChapterDrop
	// Attunement 是「调律之边界」（深渊）副本的专属奖励表，直接取自源
	// rewardboostinfo CTP。只对声明了 [dungeon index] 的副本生效，其它副本
	// 连掷骰种子都不消耗。
	Attunement *AttunementRewards
	// RewardBoxes 解析奖励包装（源的 [booster]）开一层会出什么。奖励表发出来的
	// 是包装本身，玩家该拿到的是包装里的东西，所以展开发生在掉落时；见
	// OpenRewardBoxes。为 nil 时包装原样落地，启动期会拦下这个组合。
	RewardBoxes RewardBoxSource
	// InstantlyOpenBoxes 是「调律之边界」**专用**的包装源：只把源里带 `[instantly open]`
	// 的 booster 交给服务端代开，其余 booster 原样落地让玩家自己在客户端开
	// （源标记判据见 catalog.BoosterDefinition.InstantlyOpen 与 next176 §19.3）。
	//
	// 与 RewardBoxes 分开是**故意的**：这条规则先在调律之边界验证，其它玩法沿用旧行为；
	// 为 nil 时一律用 RewardBoxes。
	InstantlyOpenBoxes RewardBoxSource
	// Omen 是千海之空深渊的征兆系统累积账（见 omen.go）。为 nil 时通关不推进。
	Omen *OmenLedger
	// ExtraDrop 是活动 1093「额外掉落奖励」：在 ENDKEEPER OF ORDER 副本里按掉落装备的
	// 品质额外给 Mystical Energy（见 extradrop.go）。为 nil 时整段跳过。
	ExtraDrop *ExtraDropRewards
	// AffixDropDisabled 对应 DFO_AFFIX_DROP_ENABLED=false：掉落完全走原生逻辑，
	// 不写 Record、不打日志。零值 false 表示开启（保持接线后的既有行为）。
	AffixDropDisabled bool
	// AffixMetrics 接收掉落命中/降级与词缀 key 分布；nil 表示不记录。
	AffixMetrics AffixMetrics
}

// AffixMetrics 是掉落侧观测的最小接口，由 internal/observation.Recorder 实现。
type AffixMetrics interface {
	RecordDropResult(result string)
	RecordAffixKeys(position string, keys []uint32)
}
type PickupReceipt struct {
	Run         string
	Map, Object uint32
	Award       Award
	Destination uint16
	Source      string
	// Mailed/MailID：拾取那一刻背包放不下，这一件改走系统邮件附件（MailID 是留审计的
	// 邮件编号），此时 Destination 不是背包格。旧回执里没有这两个键，读回来是零值。
	Mailed bool  `json:",omitempty"`
	MailID int64 `json:",omitempty"`
}

func (s *Service) Bootstrap(role Role) ([]byte, error) {
	if role.ConfigVersion != s.Catalog.Source.SaveIdentity() {
		return nil, fmt.Errorf("inventory source mismatch")
	}
	b, e := inventory.ReadBag(role.State)
	if e != nil {
		return nil, e
	}
	return protocol.InventoryRestore(b.Rows(), b.Expansion)
}

type PickupPlan struct {
	Drop     Drop
	Catalog  catalog.LootCatalog
	BagRules inventory.BagRules
}

// PlanAutoPickup 保留本地自动拾取的场景、物品归属及目录校验，不检查距离。
func (s *Service) PlanAutoPickup(role Role, session *Session, d *dungeon.Session, object uint32) (PickupPlan, error) {
	if session == nil || session.Catalog.Source.Checksum != s.Catalog.Source.Checksum || session.Rules.Model != s.Rules.Model {
		return PickupPlan{}, (fmt.Errorf("pickup without loot session"))
	}
	drop, e := session.Owned(d, role.AccountID, role.ID, role.WireID, object)
	if e != nil {
		return PickupPlan{}, (e)
	}
	if drop.BlackPurgatoryIndex != 0 {
		return PickupPlan{Drop: drop}, nil
	}
	awardCatalog, bagRules := s.Catalog, s.BagRules
	if d.Definition.Odyssey && session.Currency != nil {
		// 与 Death 里的同一判据：`session.Currency.Source` 是内层真哈希，
		// 运行期对象之间比 Checksum（比 SaveIdentity() 会恒不等，见 session.go 的注释）。
		if s.Currency == nil || session.Currency.Source != s.Catalog.Source.Checksum || session.Currency.Model != s.Currency.Model {
			return PickupPlan{}, fmt.Errorf("currency pickup policy mismatch")
		}
		awardCatalog, bagRules = session.Currency.StorageCatalog(s.Catalog), session.Currency.BagRules(s.BagRules)
	}
	return PickupPlan{Drop: drop, Catalog: awardCatalog, BagRules: bagRules}, nil
}

func (s *Service) PlanPickup(role Role, session *Session, d *dungeon.Session, r protocol.PickupRequest) (PickupPlan, error) {
	plan, err := s.PlanAutoPickup(role, session, d, r.Object)
	if err != nil || plan.Drop.BlackPurgatoryIndex != 0 {
		return plan, err
	}
	distance := func(a, b uint16) int {
		n := int(a) - int(b)
		if n < 0 {
			return -n
		}
		return n
	}
	if distance(r.ActorX, r.DropX) > int(s.Rules.MaximumPickupX) || distance(r.ActorY, r.DropY) > int(s.Rules.MaximumPickupY) {
		return PickupPlan{}, (fmt.Errorf("pickup request coordinates are too far apart"))
	}
	return plan, nil
}

// dropAffixDegradeOnce 只在第一次降级时打日志：池未初始化/部位缺失时每件 4 槽
// 装备都会走到这里，逐件打印会把日志刷满。
var dropAffixDegradeOnce sync.Once

// dropAffixSeed 由掉落对象身份派生稳定的词缀种子。
//
// 用 Run/Map/Object/Slot/Template 而不是时间或全局随机源：同一次掉落在重试拾取、
// 转邮件、重放时都得到同一组词缀，也便于测试复现。FNV-1a 只做散列，不承担随机性。
func dropAffixSeed(d Drop) uint64 {
	h := fnv.New64a()
	var buf [8]byte
	_, _ = h.Write([]byte(d.Run))
	binary.LittleEndian.PutUint32(buf[:4], d.Map)
	_, _ = h.Write(buf[:4])
	binary.LittleEndian.PutUint32(buf[:4], d.Object)
	_, _ = h.Write(buf[:4])
	binary.LittleEndian.PutUint16(buf[:2], d.Slot)
	_, _ = h.Write(buf[:2])
	binary.LittleEndian.PutUint32(buf[:4], d.Award.Template)
	_, _ = h.Write(buf[:4])
	return h.Sum64()
}

// dropEquipmentRecord 为一件掉落装备生成要持久化的 181 字节实例行。
//
// DFO_AFFIX_DROP_ENABLED=false 时直接返回 ok=false：完全走原生掉落，
// 不写 Record、不打任何日志。开启时只有模板声明了真 4 槽
// `[create random option]`、部位能映射到词缀池、且词缀池可用时才生成；
// 其余情况返回 ok=false，调用方保持原样（Record 不写）。
// Value 口径由 affix.ValueMode 决定（默认 zero）。
func (s *Service) dropEquipmentRecord(d Drop) ([]byte, bool) {
	if s.AffixDropDisabled {
		return nil, false
	}
	if s.Equipment == nil || d.Award.Template == 0 {
		return nil, false
	}
	if !s.Equipment.FourSlotCarrier(d.Award.Template) {
		return nil, false
	}
	kind, err := s.Equipment.EquipmentKind(d.Award.Template)
	if err != nil {
		return nil, false
	}
	position, ok := affix.PositionForEquipmentType(kind)
	if !ok {
		return nil, false
	}
	slots, err := affix.Roll(dropAffixSeed(d), position, affix.SlotCount)
	if err != nil {
		reason := affix.FailureKind(err)
		s.recordDrop(reason)
		dropAffixDegradeOnce.Do(func() {
			log.Printf("affix: 掉落不生成词缀（降级 %s，模板 %d）：%v", reason, d.Award.Template, err)
		})
		return nil, false
	}
	var rarity uint8
	if item, found := s.Catalog.Items[d.Award.Template]; found && item.Rarity > 0 && item.Rarity <= 255 {
		rarity = uint8(item.Rarity)
	}
	if err = affix.AssignValues(slots, rarity, dropAffixSeed(d)); err != nil {
		s.recordDrop("generate_failed")
		dropAffixDegradeOnce.Do(func() {
			log.Printf("affix: 掉落词缀取值失败（降级 generate_failed，模板 %d）：%v", d.Award.Template, err)
		})
		return nil, false
	}
	record := protocol.OrdinaryItem(0, d.Award.Template, 0)
	if err = affix.Apply(&record, slots); err != nil {
		s.recordDrop("write_failed")
		dropAffixDegradeOnce.Do(func() {
			log.Printf("affix: 掉落词缀写入失败（降级 write_failed，模板 %d）：%v", d.Award.Template, err)
		})
		return nil, false
	}
	s.recordDrop("ok")
	if s.AffixMetrics != nil {
		keys := make([]uint32, 0, len(slots))
		for _, slot := range slots {
			keys = append(keys, slot.Key)
		}
		s.AffixMetrics.RecordAffixKeys(position, keys)
	}
	return append([]byte(nil), record[:]...), true
}

func (s *Service) recordDrop(result string) {
	if s.AffixMetrics != nil {
		s.AffixMetrics.RecordDropResult(result)
	}
}

func (s *Service) PreparePickup(current Role, plan PickupPlan) (json.RawMessage, json.RawMessage, error) {
	var result PickupReceipt
	drop, awardCatalog, bagRules := plan.Drop, plan.Catalog, plan.BagRules
	b, e := inventory.ReadBag(current.State)
	if e != nil {
		return nil, nil, e
	}
	var slot uint16
	if drop.Award.Template != 0 && awardCatalog.Items[drop.Award.Template].Kind != "stackable" {
		// Gear goes to the bag's equipment range with its own durability,
		// not into a stackable category slot.
		var slots []uint16
		added := len(b.Equipment)
		b, slots, e = b.AddEquipment(s.Equipment, s.BagRules.EquipmentSlots, drop.Award.Template, drop.Award.Amount)
		if e != nil {
			return nil, nil, e
		}
		slot = slots[0]
		// 掉落生成的 4 槽词缀只写在这里：AddEquipment 被 GM/任务/商店共用，不能动它。
		if record, ok := s.dropEquipmentRecord(drop); ok {
			for i := added; i < len(b.Equipment); i++ {
				b.Equipment[i].Record = append([]byte(nil), record...)
			}
		}
	} else if b, slot, e = b.Add(awardCatalog, bagRules, drop.Award.Template, drop.Award.Amount); e != nil {
		return nil, nil, e
	}
	updated, e := inventory.SaveBag(current.State, b)
	if e != nil {
		return nil, nil, e
	}
	result = PickupReceipt{Run: drop.Run, Map: drop.Map, Object: drop.Object, Award: drop.Award, Destination: slot, Source: s.Catalog.Source.SaveIdentity()}
	receipt, e := json.Marshal(result)
	return updated, receipt, e
}

// PreparePickupToMail 是背包放不下时的拾取出口：用与 PreparePickup 同一套判据决定这一件
// 是装备还是堆叠物，并按同一条实例规则（装备的耐久与训练封存）造出邮件附件。
// 背包一格都不动 —— 落地发生在邮件表里，所以这里不返回新的角色状态。
//
// 堆叠物按**主目录**（s.Catalog）复核，不看 plan.Catalog：领取邮件那一步用的就是
// `w.loot.Catalog`，而奥德赛货币只存在于会话的存储目录里，照 plan.Catalog 造附件会得到
// 一封领不出来的信。主目录认不出就报错，让这次拾取照旧整笔拒绝、物品留在地上。
//
// 金币（模板 0）永不进来：它有独立的计数、不存在容量问题。
func (s *Service) PreparePickupToMail(current Role, plan PickupPlan) (inventory.MailItem, error) {
	drop, awardCatalog := plan.Drop, plan.Catalog
	if drop.Award.Template < 2 || drop.Award.Amount == 0 {
		return inventory.MailItem{}, fmt.Errorf("pickup award cannot be mailed")
	}
	b, e := inventory.ReadBag(current.State)
	if e != nil {
		return inventory.MailItem{}, e
	}
	if awardCatalog.Items[drop.Award.Template].Kind != "stackable" {
		item, err := b.MailEquipment(s.Equipment, drop.Award.Template)
		if err != nil {
			return inventory.MailItem{}, err
		}
		// 与地面拾取同一份记录：attachment 里的 Record 逐字节相同，领取时
		// mailbox 用存档行覆盖，不需要在领取侧再生成一次。
		if record, ok := s.dropEquipmentRecord(drop); ok && item.Equipment != nil {
			item.Equipment.Record = append([]byte(nil), record...)
		}
		return item, nil
	}
	if main, ok := s.Catalog.Items[drop.Award.Template]; !ok || main.Kind != "stackable" {
		return inventory.MailItem{}, fmt.Errorf("pickup award cannot be claimed from mail: %d", drop.Award.Template)
	}
	item := inventory.MailItem{Stack: &inventory.BagItem{Template: drop.Award.Template, Amount: drop.Award.Amount, ExpireTime: inventory.GrantExpireTime}}
	if _, e = item.Row(); e != nil {
		return inventory.MailItem{}, e
	}
	return item, nil
}
