//go:build windows

package launcher

import (
	"runtime"
	"strings"
	"testing"
)

func TestWrapperCommandLineShape(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("命令行转义是 Windows 的行为")
	}
	wrapper := clientWrapper{Host: `C:\mods\localization-host.exe`, DLL: `C:\mods\localization.dll`}
	argv := wrapper.Argv(`C:\client\DFO.exe`, []string{"13?payload"})
	line := buildClientCommandLine(argv[0], argv[1:])
	want := `C:\mods\localization-host.exe C:\client\DFO.exe C:\mods\localization.dll 13?payload`
	if line != want {
		t.Fatalf("命令行 = %q，want %q", line, want)
	}
	if got := strings.Count(line, "localization-host.exe"); got != 1 {
		t.Fatalf("宿主路径出现了 %d 次（应当只有一次 argv[0]）：%q", got, line)
	}

	// 含空格的路径要被转义（syscall.EscapeArg 的口径），顺序不变。
	spaced := wrapper.Argv(`C:\my client\DFO.exe`, []string{"13?payload"})
	line = buildClientCommandLine(spaced[0], spaced[1:])
	if !strings.HasPrefix(line, `"C:\mods\localization-host.exe" `) &&
		!strings.HasPrefix(line, `C:\mods\localization-host.exe `) {
		t.Fatalf("命令行开头不对：%q", line)
	}
	if !strings.Contains(line, `"C:\my client\DFO.exe"`) {
		t.Fatalf("含空格的客户端路径必须被引号包住：%q", line)
	}
}
