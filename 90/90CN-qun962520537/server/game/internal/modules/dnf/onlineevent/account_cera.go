package onlineevent

// 活动奖励里的"点券"直接进账号共享钱包：dnf_accounts.metadata_json["account_cera"]。
// 这里只做 metadata 级累加，写库由调用方在结算事务内用 SaveAccountMetadataEntry 完成，
// 保证"领取状态"和"点券到账"同事务提交。
//
// 说明：客户端钱包是 i32，超过 math.MaxInt32 的值没有意义，超过时夹到上限。

import (
	"math"
	"strconv"
	"strings"

	repo "longheng.io/server/internal/modules/dnf/repository"
)

const accountCeraMetadataKey = "account_cera"

// applyAccountCeraGrant 把 amount 累加进账号 metadata，返回新余额；0 表示已到上限未改动。
func applyAccountCeraGrant(account *repo.AccountRecord, amount int64) (int64, error) {
	if account == nil || amount <= 0 {
		return 0, nil
	}
	balance, err := strconv.ParseInt(strings.TrimSpace(account.Metadata[accountCeraMetadataKey]), 10, 64)
	if err != nil {
		balance = 0
	}
	if balance < 0 {
		balance = 0
	}
	next := balance + amount
	if next > math.MaxInt32 {
		next = math.MaxInt32
	}
	if next <= balance {
		return 0, nil
	}
	if account.Metadata == nil {
		account.Metadata = map[string]string{}
	}
	account.Metadata[accountCeraMetadataKey] = strconv.FormatInt(next, 10)
	return next, nil
}
