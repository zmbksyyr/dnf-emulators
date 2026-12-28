// playersim：命令行「从零拉取」自检器（发版前门禁 / 排障复用）。
//
// 它回答业主那句话："我本地怎么启动都行，但是分享后大家就不行，我怎么可以测试" ——
// 在 %TEMP% 下造一个全新目录，里面**只放一个启动器 exe**，然后跑启动器自己那条
// "启动即补齐"链路（缺什么就从发布源补什么），逐包打印"谁提供的 / 下了多少 / 解压到哪 /
// sha256 校验结果"，最后给 PASS/FAIL 与退出码（0=PASS，非 0=FAIL）。
//
// 用法：
//
//	playersim                       # empty 用例：干净目录 + 真实网络（业主最想看的）
//	playersim -case offline         # 离线自用包：零下载即可就绪
//	playersim -case no-network      # 唯一的源不可达：如实报错、无半成品残留
//	playersim -case bad-primary     # 源地址对但分支/清单取不到（真实 404）：如实报错、不静默换源、无残留
//	playersim -keep                 # 保留临时目录，跑完自己进去看
//	playersim -report out.txt       # 把整份报告另存一份（便于贴给业主）
//	playersim -runner exe           # 让干净目录里那个 exe 自己跑（需管理员 + 新构建的 exe）
//
// 红线：不编译、不起服务端（不碰 7001）、不碰整合包与 C:\Game\dof\115us\tools，
// 跑完自动清理临时目录与任何 *.admin-guard。
package main

import (
	"flag"
	"fmt"
	"os"
	"strings"
	"time"

	"dfolauncher/internal/playersim"
)

func main() {
	var (
		caseName    = flag.String("case", playersim.CaseEmpty, "用例："+strings.Join(playersim.CaseNames(), " | "))
		exePath     = flag.String("exe", "", "放进干净目录的启动器 exe（缺省：仓库根的 DFO-115US单机一键启动器.exe）")
		runner      = flag.String("runner", playersim.RunnerInProc, "谁来跑补齐链路："+strings.Join(playersim.RunnerNames(), " | "))
		offlinePack = flag.String("offline-pack", "", "offline 用例要解的离线自用包（缺省自动查找 DFO-115US-离线自用包-*.zip）")
		keep        = flag.Bool("keep", false, "保留临时目录（默认跑完删掉）")
		tempBase    = flag.String("temp-base", "", "临时目录的父目录（缺省 %TEMP%）")
		reportPath  = flag.String("report", "", "把整份报告另存到该文件")
		exeTimeout  = flag.Duration("exe-timeout", 30*time.Minute, "runner=exe 时的墙钟上限")
	)
	flag.Usage = usage
	flag.Parse()

	caseValue, ok := playersim.ParseCase(*caseName)
	if !ok {
		fmt.Fprintf(os.Stderr, "未知用例 %q：只认 %s\n", *caseName, strings.Join(playersim.CaseNames(), " / "))
		os.Exit(2)
	}
	runnerValue, ok := playersim.ParseRunner(*runner)
	if !ok {
		fmt.Fprintf(os.Stderr, "未知运行者 %q：只认 %s\n", *runner, strings.Join(playersim.RunnerNames(), " / "))
		os.Exit(2)
	}

	result, err := playersim.Gate(playersim.Options{
		Case:        caseValue,
		ExePath:     *exePath,
		Runner:      runnerValue,
		OfflinePack: *offlinePack,
		Keep:        *keep,
		TempBase:    *tempBase,
		ReportPath:  *reportPath,
		ExeTimeout:  *exeTimeout,
		// Gate 造的就是自检自己的临时目录：允许用例改写那里的发布源设置。
		AllowSetup: true,
	})
	if err != nil {
		fmt.Fprintf(os.Stderr, "自检没法开跑：%v\n", err)
		os.Exit(1)
	}
	fmt.Print(result.Text)
	os.Exit(result.ExitCode())
}

func usage() {
	// 用 WriteString 而不是 fmt.Fprint：帮助文本里有 "%TEMP%"，fmt 会把它当成格式动词
	// （go vet 也会报 "possible Printf formatting directive %T"）。
	_, _ = os.Stderr.WriteString(`DFO-115US「从零拉取」自检（playersim）

用法：playersim [参数]

参数：
  -case <用例>          empty | offline | no-network | bad-primary（缺省 empty）
                          empty       干净目录 + 真实网络：缺什么就从发布源补什么
                          offline     把离线自用包解到临时目录，验证零下载即可就绪
                          no-network  源指向不可达地址：如实报错、无半成品残留
                          bad-primary 源地址对但分支/清单取不到（真实 404）：如实报错、不静默换源、无残留
  -exe <路径>           放进干净目录的启动器 exe（缺省：仓库根的 DFO-115US单机一键启动器.exe）
  -runner <运行者>      inproc | exe | auto（缺省 inproc）
                          inproc  本进程跑启动器那条补齐链路（不需要任何权限）
                          exe     让干净目录里那个 exe 自己跑（需管理员 + 带 --playersim 的新构建）
                          auto    先试 exe，起不来就退回 inproc 并写明原因
  -offline-pack <zip>   offline 用例要解的离线包（缺省自动查找）
  -keep                 保留临时目录（默认跑完自动删掉）
  -temp-base <目录>     临时目录的父目录（缺省 %TEMP%）
  -report <文件>        把整份报告另存一份
  -exe-timeout <时长>   runner=exe 时的墙钟上限（缺省 30m）

退出码：0=PASS，1=FAIL（可直接接进发布前门禁），2=参数错。

红线：不编译、不起服务端（不碰 7001）、不碰整合包与 tools/；跑完清理临时目录与 *.admin-guard。
`)
}
