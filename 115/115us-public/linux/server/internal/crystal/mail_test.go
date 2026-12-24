package crystal_test

import (
	"context"
	"encoding/json"
	"errors"
	"path/filepath"
	"strings"
	"testing"

	"dfolan/internal/crystal"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
)

func openMailStore(t *testing.T, name string) (context.Context, *database.Store, int64, database.Character) {
	t.Helper()
	ctx := context.Background()
	store, err := database.Open(ctx, database.Config{SQLitePath: filepath.Join(t.TempDir(), name+".db"), MaxConnections: 2})
	if err != nil {
		t.Fatalf("open: %v", err)
	}
	t.Cleanup(func() { store.Close() })
	account, err := store.DevelopmentAccount(ctx, name)
	if err != nil {
		t.Fatal(err)
	}
	version := strings.Repeat("a", 64)
	role, err := store.CreateCharacter(ctx, database.Character{
		AccountID: account, Name: "OverflowRole", ConfigVersion: version,
		Request: []byte{0}, State: json.RawMessage(`{"gold":0}`),
	}, 4)
	if err != nil {
		t.Fatal(err)
	}
	return ctx, store, account, role
}

// 溢出 2500（入账 3500、单槽上限 1000）必须拆成 1000+1000+500 的附件，
// 且只发给触发角色、余额保留 1000。
func TestGrantToRoleMailsOverflowSplit(t *testing.T) {
	ctx, store, account, role := openMailStore(t, "crystal-overflow-mail")
	service, err := crystal.New(store, 1000)
	if err != nil {
		t.Fatal(err)
	}
	service.SetMailer(store)

	result, err := service.GrantToRole(ctx, account, role.ID, role.ConfigVersion, "overflow-2500", 3033, 3500)
	if err != nil {
		t.Fatalf("grant to role: %v", err)
	}
	if result.Stored != 1000 || result.Overflow != 2500 || result.Balance != 1000 {
		t.Fatalf("grant result = %+v, want stored=1000 overflow=2500 balance=1000", result)
	}
	mails, err := store.Mailbox(ctx, account, role.ID)
	if err != nil || len(mails) != 1 {
		t.Fatalf("mailbox = %d mail(s), %v; want exactly the overflow mail", len(mails), err)
	}
	if mails[0].SenderName != crystal.OverflowMailSender || !strings.Contains(mails[0].Text, "15 天内领取") {
		t.Fatalf("mail copy = %q / %q", mails[0].SenderName, mails[0].Text)
	}
	amounts := make([]uint32, 0, len(mails[0].Assets))
	for _, asset := range mails[0].Assets {
		var item inventory.MailItem
		if err := json.Unmarshal(asset.Item, &item); err != nil {
			t.Fatalf("decode asset: %v", err)
		}
		if item.Stack == nil || item.Stack.Template != 3033 {
			t.Fatalf("asset = %+v, want template 3033", item)
		}
		amounts = append(amounts, item.Stack.Amount)
	}
	if len(amounts) != 3 || amounts[0] != 1000 || amounts[1] != 1000 || amounts[2] != 500 {
		t.Fatalf("attachment amounts = %v, want [1000 1000 500]", amounts)
	}
	balances, err := service.Balance(ctx, account)
	if err != nil || balances[3033] != 1000 {
		t.Fatalf("balance = %v, %v; want 1000", balances, err)
	}
}

type failingMailer struct{}

func (failingMailer) SendCrystalOverflowMail(context.Context, int64, int64, string, string, []crystal.MailGrant) (int64, bool, error) {
	return 0, false, errors.New("mail down")
}

// 邮件失败只记日志：已入账的 1000 不能被回滚，余额结果与 Overflow 保持不变。
func TestGrantToRoleMailFailureKeepsBalance(t *testing.T) {
	ctx, store, account, role := openMailStore(t, "crystal-overflow-fail")
	service, err := crystal.New(store, 1000)
	if err != nil {
		t.Fatal(err)
	}
	service.SetMailer(failingMailer{})

	result, err := service.GrantToRole(ctx, account, role.ID, role.ConfigVersion, "overflow-fail", 3033, 3500)
	if err != nil {
		t.Fatalf("mail failure must not fail the grant: %v", err)
	}
	if result.Stored != 1000 || result.Overflow != 2500 || result.Balance != 1000 {
		t.Fatalf("grant result = %+v, want stored=1000 overflow=2500 balance=1000", result)
	}
	balances, err := service.Balance(ctx, account)
	if err != nil || balances[3033] != 1000 {
		t.Fatalf("stored balance = %v, %v; want 1000 kept", balances, err)
	}
	mails, err := store.Mailbox(ctx, account, role.ID)
	if err != nil || len(mails) != 0 {
		t.Fatalf("mailbox = %d, %v; want no mail from the failing sender", len(mails), err)
	}
}
