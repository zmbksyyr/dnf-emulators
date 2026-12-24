package config

import (
	"fmt"
	"os"
	"strings"
	"testing"
)

// 账号名的两条判据分工要钉住：NormalizeAccount 只清空白、空值回落默认名，但**不**把不合法的
// 名字静默改成默认名。账号名决定"这一局的存档归谁"，静默改写会把角色存到别人名下，界面上
// 一点痕迹都没有。拒绝由 ValidateAccount 负责。
func TestAccountNormalizeAndValidate(t *testing.T) {
	if got := NormalizeAccount("  Tomeu-2  "); got != "Tomeu-2" {
		t.Errorf("应只清首尾空白，实际 %q", got)
	}
	if got := NormalizeAccount("   "); got != AccountDefault {
		t.Errorf("空值应回落默认账号，实际 %q", got)
	}
	if got := NormalizeAccount("玩家"); got != "玩家" {
		t.Errorf("不合法的名字不该被静默改写，实际 %q", got)
	}
	for _, ok := range []string{"probe", "Tomeu-2", "a", strings.Repeat("a", AccountMaxLength)} {
		if err := ValidateAccount(ok); err != nil {
			t.Errorf("%q 该被接受，却报 %v", ok, err)
		}
	}
	for _, bad := range []string{"", "玩家", "probe?2", "a b", "a=b", "Tomeu.2", strings.Repeat("a", AccountMaxLength+1)} {
		if err := ValidateAccount(bad); err == nil {
			t.Errorf("%q 该被拒绝", bad)
		}
	}
}

// 读写往返：缺省是默认账号，SetAccount 后读回同一个名字，并排进"用过的账号"下拉。
// 名字不合法时一个字节都不写——设置文件已经存在时更要证明这点，否则业主改错名字会把整份
// 设置一起赔进去。
func TestAccountRoundTripAndRejection(t *testing.T) {
	root := t.TempDir()
	if got := Account(root); got != AccountDefault {
		t.Fatalf("缺省应为默认账号，实际 %q", got)
	}
	if err := SetAccount(root, " Tomeu-2 "); err != nil {
		t.Fatal(err)
	}
	if got := Account(root); got != "Tomeu-2" {
		t.Fatalf("写入后应读回 Tomeu-2，实际 %q", got)
	}
	if got := KnownAccounts(root); len(got) != 2 || got[0] != "Tomeu-2" || got[1] != AccountDefault {
		t.Fatalf("下拉应为「当前账号 + 默认账号」，实际 %v", got)
	}
	if err := SetAccount(root, "Tomeu-2"); err != nil {
		t.Fatal(err)
	}
	if got := KnownAccounts(root); len(got) != 2 {
		t.Fatalf("重复选同一个账号不该把下拉越拉越长，实际 %v", got)
	}

	// 先放一份别的设置，再用不合法的名字去写：文件必须逐字节没动。
	if err := SaveWindowState(root, 1000, 700, true); err != nil {
		t.Fatal(err)
	}
	before, err := os.ReadFile(SettingsPath(root))
	if err != nil {
		t.Fatal(err)
	}
	rejected := SetAccount(root, "玩家 1")
	if rejected == nil {
		t.Fatal("不合法的名字该报错")
	}
	if !strings.Contains(rejected.Error(), "不合法") {
		t.Errorf("拒绝理由要能直接念给业主听，实际 %q", rejected.Error())
	}
	after, err := os.ReadFile(SettingsPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if string(before) != string(after) {
		t.Fatal("拒绝时不该写盘")
	}
	if got := Account(root); got != "Tomeu-2" {
		t.Fatalf("账号不该被改掉，实际 %q", got)
	}
}

// 环境变量口径：只有非默认账号才注入 DFO_ACCOUNT，默认账号必须返回空串。
//
// 空串 = "一个键都不加"，服务端用它自己的缺省；写成 DFO_ACCOUNT=probe 会让旧服务端二进制
// 与新的走出两条不同的代码路径，而启动器这边看不出来。
func TestAccountEnv(t *testing.T) {
	if got := AccountEnv("Tomeu-2"); got != "DFO_ACCOUNT=Tomeu-2" {
		t.Errorf("非默认账号应注入，实际 %q", got)
	}
	if got := AccountEnv("  Tomeu-2 "); got != "DFO_ACCOUNT=Tomeu-2" {
		t.Errorf("应容忍首尾空白，实际 %q", got)
	}
	if got := AccountEnv(AccountDefault); got != "" {
		t.Errorf("默认账号不该注入任何变量，实际 %q", got)
	}
	if got := AccountEnv(""); got != "" {
		t.Errorf("空值按默认账号处理，应为空串，实际 %q", got)
	}
	if got := AccountEnv("   "); got != "" {
		t.Errorf("纯空白按默认账号处理，应为空串，实际 %q", got)
	}
}

// 服务端已有但启动器从没选过的账号也要能进下拉：启动器自己不建档，名字归谁只有服务端知道
// （GM 窗口读概览时拿到列表后调这个函数）。它不能改当前选中的那一个。
func TestRememberAccountsMergesServerList(t *testing.T) {
	root := t.TempDir()
	if err := SetAccount(root, "Tomeu-2"); err != nil {
		t.Fatal(err)
	}
	if err := RememberAccounts(root, []string{"alpha", "玩家", "beta"}); err != nil {
		t.Fatal(err)
	}
	if got := Account(root); got != "Tomeu-2" {
		t.Fatalf("同步服务端列表不该改掉当前账号，实际 %q", got)
	}
	got := KnownAccounts(root)
	if len(got) != 4 || got[0] != "Tomeu-2" {
		t.Fatalf("下拉 = %v，期望当前账号排最前共 4 条", got)
	}
	for _, want := range []string{"alpha", "beta", AccountDefault} {
		if !containsAccount(got, want) {
			t.Errorf("下拉少了 %q，实际 %v", want, got)
		}
	}
	for _, name := range got {
		if name == "玩家" {
			t.Fatalf("不合法的名字不该进下拉（选了必然启动失败），实际 %v", got)
		}
	}

	// 服务端报上来的大小写变体去重成一条，保住先出现的那个写法：下拉里两行只差大小写的
	// 同一个账号，业主没法判断选哪一行。
	if err := RememberAccounts(root, []string{"Alpha"}); err != nil {
		t.Fatal(err)
	}
	got = KnownAccounts(root)
	if len(got) != 4 {
		t.Fatalf("大小写重复不该加长下拉，实际 %v", got)
	}
	if !containsAccount(got, "alpha") {
		t.Errorf("该保住先出现的拼写，实际 %v", got)
	}
	for _, name := range got {
		if name == "Alpha" {
			t.Errorf("下拉里同时出现了 %v（同一账号的两条）", got)
		}
	}

	// 列表没变化时不写盘：白占一次写锁事小，把「设置文件被别处改过」的冲突误报出来事大。
	before, err := os.ReadFile(SettingsPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if err := RememberAccounts(root, []string{"alpha", "beta"}); err != nil {
		t.Fatal(err)
	}
	after, err := os.ReadFile(SettingsPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if string(before) != string(after) {
		t.Fatal("列表未变化时不该重写设置文件")
	}
}

// 下拉只服务界面，无限增长没有意义：封顶后当前账号仍然排最前。
func TestRememberAccountsCap(t *testing.T) {
	root := t.TempDir()
	names := make([]string, 0, accountUsedLimit+5)
	for index := 0; index < accountUsedLimit+5; index++ {
		names = append(names, fmt.Sprintf("acc-%02d", index))
	}
	if err := RememberAccounts(root, names); err != nil {
		t.Fatal(err)
	}
	if got := KnownAccounts(root); len(got) != accountUsedLimit {
		t.Fatalf("下拉应封顶 %d 条，实际 %d 条", accountUsedLimit, len(got))
	}
	if got := Account(root); got != AccountDefault {
		t.Fatalf("当前账号仍应是默认账号，实际 %q", got)
	}
	if got := KnownAccounts(root)[0]; got != AccountDefault {
		t.Errorf("默认账号该排最前，实际 %q", got)
	}
}

// 账号与游戏模式/启动档位/窗口状态共用 launcher.settings.json 的读写，互不覆盖。
func TestAccountKeepsOtherSettings(t *testing.T) {
	root := t.TempDir()
	if err := SetGameMode(root, GameModeOdyssey); err != nil {
		t.Fatal(err)
	}
	if err := SaveWindowState(root, 1000, 700, true); err != nil {
		t.Fatal(err)
	}
	if err := SetAccount(root, "Tomeu-2"); err != nil {
		t.Fatal(err)
	}
	w, h, mx := WindowState(root)
	if w != 1000 || h != 700 || !mx {
		t.Fatalf("窗口状态被破坏：%d x %d max=%v", w, h, mx)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Fatalf("游戏模式被破坏，实际 %q", got)
	}
	// 反向：再写模式也不该把账号弄丢
	if err := SetGameMode(root, GameModeScenario); err != nil {
		t.Fatal(err)
	}
	if got := Account(root); got != "Tomeu-2" {
		t.Fatalf("写游戏模式后账号 = %q", got)
	}
	if got := GameMode(root); got != GameModeScenario {
		t.Fatalf("写游戏模式后模式 = %q", got)
	}
}

// root 为空（没找到整合包目录）时读侧必须回落默认账号、写侧必须报错，不能退化成相对路径
// 把设置写进进程的当前目录、还回个"成功"。
func TestAccountWithoutPackageRoot(t *testing.T) {
	if got := Account(""); got != AccountDefault {
		t.Errorf("读侧应回落默认账号，实际 %q", got)
	}
	if got := KnownAccounts(""); len(got) != 1 || got[0] != AccountDefault {
		t.Errorf("读侧至少还能选默认账号，实际 %v", got)
	}
	if err := SetAccount("", "Tomeu-2"); err == nil {
		t.Error("写侧该报错")
	}
	if err := RememberAccounts("", []string{"alpha"}); err == nil {
		t.Error("写侧该报错")
	}
}
