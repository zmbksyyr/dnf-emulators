package database

import (
	"context"
	"sort"
)

// 晶体周聚合（crystal_ledger，迁移 0046）。
//
// 口径必须与写入侧（internal/crystal）一致，且满足对账式：
//
//	本周产出 - 本周消耗 = 本周材料栏余额净变化
//
// 溢出邮件的处理是这条式子的关键：
//   - 签发溢出时，晶体没有进入材料栏，而是记一条 grant(source=mail)：它是在途，
//     不是余额。
//   - 领取时记一对同 ref 的流水：spend(source=mail)（邮件侧转出）+
//     grant(source=mail-claim)（余额侧转入），见 crystal.ClaimTransferEntries。
//
// 因此聚合剔除 source=mail 的两笔在途流水（签发 grant / 领取 spend），
// 保留 source=mail-claim —— 它才是余额真正增加的那一笔。若把 mail-claim 也剔除，
// 玩家领取的晶体就会从产出里消失，净变化反而少算。在途部分单独放在
// MailIssued / MailClaimed / MailInTransit，不混入 Net。
//
// 注意：crystal_ledger.source 的字符串由 internal/crystal 写入；本包不能反向
// 依赖它（crystal 已依赖 database），所以这里保留同值常量，并由
// crystal_week_test.go 用真实写入侧常量构造流水来锁定一致性。
const crystalMailSource = "mail"

type crystalWeekQueries interface {
	CrystalLedgerWeekBuckets(context.Context, int64, string) ([]CrystalLedgerBucketRow, error)
	CrystalWeekTopGranters(context.Context, string, int) ([]CrystalWeekTopProducer, error)
}

// CrystalLedgerBucketRow 是 crystal_ledger 按 tier/source/direction 折叠后的
// 只读投影，聚合口径在 Go 侧完成，SQL 只做分组求和。
type CrystalLedgerBucketRow struct {
	Tier      string
	Source    string
	Direction string
	Amount    int64
}

type CrystalWeekTier struct {
	Tier     string `json:"tier"`
	Produced int64  `json:"produced"`
	Consumed int64  `json:"consumed"`
	Net      int64  `json:"net"`
}

type CrystalWeekSource struct {
	Source  string `json:"source"`
	Label   string `json:"label"`
	Grant   int64  `json:"grant"`
	Spend   int64  `json:"spend"`
	Net     int64  `json:"net"`
	Counted bool   `json:"counted"` // false = 溢出邮件在途，不计入 Net
}

type CrystalWeekSummary struct {
	AccountID     int64               `json:"account_id"`
	WeekKey       string              `json:"week_key"`
	Produced      int64               `json:"produced"`
	Consumed      int64               `json:"consumed"`
	Net           int64               `json:"net"`
	MailIssued    int64               `json:"mail_issued"`
	MailClaimed   int64               `json:"mail_claimed"`
	MailInTransit int64               `json:"mail_in_transit"`
	ByTier        []CrystalWeekTier   `json:"by_tier"`
	BySource      []CrystalWeekSource `json:"by_source"`
}

type CrystalWeekTopProducer struct {
	AccountID int64 `json:"account_id"`
	Granted   int64 `json:"granted"`  // 总发放：含在途邮件，不含领取转入
	Produced  int64 `json:"produced"` // 入余额产出
	Consumed  int64 `json:"consumed"`
	Net       int64 `json:"net"`
}

func crystalSourceLabel(source string) string {
	switch source {
	case "decomp":
		return "分解"
	case "dungeon":
		return "副本"
	case "shop":
		return "商店"
	case "mail":
		return "溢出邮件（在途）"
	case "mail-claim":
		return "溢出邮件领取"
	case "activity":
		return "活动"
	case "compensation":
		return "补偿"
	case "gm":
		return "GM"
	case "unspecified":
		return "未分类"
	default:
		return source
	}
}

// CrystalWeekSummary 返回某账号某一自然周（week_key 由 crystal.WeekKey 生成）
// 的产出/消耗/净变化，以及按 tier、source 的拆分。
func (s *Store) CrystalWeekSummary(ctx context.Context, accountID int64, weekKey string) (CrystalWeekSummary, error) {
	buckets, err := s.queries.CrystalLedgerWeekBuckets(ctx, accountID, weekKey)
	if err != nil {
		return CrystalWeekSummary{}, err
	}
	return buildCrystalWeekSummary(accountID, weekKey, buckets), nil
}

// CrystalWeekTopProducers 返回全服某一自然周的总发放 Top N 账号，按总发放降序。
// 用于发现异常产出；limit 由调用方给，SQL 层再兜底到 1..500。
func (s *Store) CrystalWeekTopProducers(ctx context.Context, weekKey string, limit int) ([]CrystalWeekTopProducer, error) {
	return s.queries.CrystalWeekTopGranters(ctx, weekKey, limit)
}

func buildCrystalWeekSummary(accountID int64, weekKey string, buckets []CrystalLedgerBucketRow) CrystalWeekSummary {
	summary := CrystalWeekSummary{
		AccountID: accountID,
		WeekKey:   weekKey,
		ByTier:    []CrystalWeekTier{},
		BySource:  []CrystalWeekSource{},
	}
	type tierTotals struct{ produced, consumed int64 }
	tiers := make(map[string]*tierTotals, 4)
	sources := make(map[string]*CrystalWeekSource, 8)
	for _, bucket := range buckets {
		src := sources[bucket.Source]
		if src == nil {
			src = &CrystalWeekSource{Source: bucket.Source, Label: crystalSourceLabel(bucket.Source)}
			sources[bucket.Source] = src
		}
		switch bucket.Direction {
		case "grant":
			src.Grant += bucket.Amount
		case "spend":
			src.Spend += bucket.Amount
		}
		tier := tiers[bucket.Tier]
		if tier == nil {
			tier = &tierTotals{}
			tiers[bucket.Tier] = tier
		}
		if bucket.Source == crystalMailSource {
			// 在途邮件：只体现在 MailIssued / MailClaimed，不进入产出、消耗、净变化。
			switch bucket.Direction {
			case "grant":
				summary.MailIssued += bucket.Amount
			case "spend":
				summary.MailClaimed += bucket.Amount
			}
			continue
		}
		switch bucket.Direction {
		case "grant":
			summary.Produced += bucket.Amount
			tier.produced += bucket.Amount
		case "spend":
			summary.Consumed += bucket.Amount
			tier.consumed += bucket.Amount
		}
	}
	summary.Net = summary.Produced - summary.Consumed
	summary.MailInTransit = summary.MailIssued - summary.MailClaimed
	for name, tier := range tiers {
		summary.ByTier = append(summary.ByTier, CrystalWeekTier{
			Tier:     name,
			Produced: tier.produced,
			Consumed: tier.consumed,
			Net:      tier.produced - tier.consumed,
		})
	}
	sort.Slice(summary.ByTier, func(i, j int) bool { return summary.ByTier[i].Tier < summary.ByTier[j].Tier })
	for _, src := range sources {
		src.Net = src.Grant - src.Spend
		src.Counted = src.Source != crystalMailSource
		summary.BySource = append(summary.BySource, *src)
	}
	sort.Slice(summary.BySource, func(i, j int) bool { return summary.BySource[i].Source < summary.BySource[j].Source })
	return summary
}

func (q *sqliteQueries) CrystalLedgerWeekBuckets(ctx context.Context, accountID int64, weekKey string) ([]CrystalLedgerBucketRow, error) {
	rows, err := q.query(ctx, `
		SELECT tier, source, direction, SUM(amount)
		  FROM crystal_ledger
		 WHERE account_id = ? AND week_key = ?
		 GROUP BY tier, source, direction
		 ORDER BY tier, source, direction`, accountID, weekKey)
	if err != nil {
		return nil, storageError(err)
	}
	defer rows.Close()
	var out []CrystalLedgerBucketRow
	for rows.Next() {
		var bucket CrystalLedgerBucketRow
		if err := rows.Scan(&bucket.Tier, &bucket.Source, &bucket.Direction, &bucket.Amount); err != nil {
			return nil, storageError(err)
		}
		out = append(out, bucket)
	}
	return out, storageError(rows.Err())
}

func (q *sqliteQueries) CrystalWeekTopGranters(ctx context.Context, weekKey string, limit int) ([]CrystalWeekTopProducer, error) {
	if limit <= 0 {
		limit = 50
	}
	if limit > 500 {
		limit = 500
	}
	rows, err := q.query(ctx, `
		SELECT account_id,
		       SUM(CASE WHEN direction = 'grant' AND source <> 'mail-claim' THEN amount ELSE 0 END) AS granted,
		       SUM(CASE WHEN direction = 'grant' AND source <> 'mail' THEN amount ELSE 0 END) AS produced,
		       SUM(CASE WHEN direction = 'spend' AND source <> 'mail' THEN amount ELSE 0 END) AS consumed
		  FROM crystal_ledger
		 WHERE week_key = ?
		 GROUP BY account_id
		HAVING granted > 0
		 ORDER BY granted DESC, account_id ASC
		 LIMIT ?`, weekKey, limit)
	if err != nil {
		return nil, storageError(err)
	}
	defer rows.Close()
	var out []CrystalWeekTopProducer
	for rows.Next() {
		var row CrystalWeekTopProducer
		if err := rows.Scan(&row.AccountID, &row.Granted, &row.Produced, &row.Consumed); err != nil {
			return nil, storageError(err)
		}
		row.Net = row.Produced - row.Consumed
		out = append(out, row)
	}
	return out, storageError(rows.Err())
}
