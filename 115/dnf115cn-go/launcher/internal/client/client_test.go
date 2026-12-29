package client

import (
	"dnflocal-launcher/internal/testutil"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestBuildPlanPreservesArgsCwdAndFiltersScaffoldingEnv(t *testing.T) {
	root := testutil.TempDir(t)
	exe := filepath.Join(root, "DNF.exe")
	if err := os.WriteFile(exe, []byte("fixture"), 0o644); err != nil {
		t.Fatal(err)
	}
	t.Setenv("GLAUNCHER_MOCK_LOGIN_JSON", `{"bad":true}`)
	t.Setenv("GLAUNCHER_TRACE_NET_IO", "1")
	t.Setenv("DSH_CLIENT_EXTRA_ARGS", "-fake")
	t.Setenv("DNF_LAUNCHER_TEST_KEEP", "keep-me")

	args := []string{"-StartFromLauncher", "-host-ip=127.0.0.1", "-host-port=39400", "-server_type=3", "-cmd_option=99", "-channel_id=1"}
	overrides := map[string]string{"GLAUNCHER_MOCK_LOGIN_JSON": "override-should-not-leak", "DNF_LAUNCHER_TEST_EXTRA": "v"}
	plan, err := BuildPlan(exe, args, root, overrides, 45, true)
	if err != nil {
		t.Fatalf("BuildPlan: %v", err)
	}
	if plan.Cwd != root || plan.Executable != exe {
		t.Fatalf("plan paths: %+v", plan)
	}
	if len(plan.Args) != len(args) {
		t.Fatalf("args len=%d want %d", len(plan.Args), len(args))
	}
	for i := range args {
		if plan.Args[i] != args[i] {
			t.Fatalf("arg[%d]=%q want %q", i, plan.Args[i], args[i])
		}
	}
	envMap := map[string]string{}
	for _, item := range plan.Env {
		if i := strings.IndexByte(item, '='); i >= 0 {
			envMap[strings.ToUpper(item[:i])] = item[i+1:]
		}
	}
	if _, ok := envMap["DSH_CLIENT_EXTRA_ARGS"]; ok {
		t.Fatalf("DSH_CLIENT_EXTRA_ARGS leaked into plan env")
	}
	if _, ok := envMap["GLAUNCHER_TRACE_NET_IO"]; ok {
		t.Fatalf("GLAUNCHER_TRACE_NET_IO leaked into plan env")
	}
	if envMap["GLAUNCHER_MOCK_LOGIN_JSON"] != "override-should-not-leak" {
		t.Fatalf("override not applied: %q", envMap["GLAUNCHER_MOCK_LOGIN_JSON"])
	}
	if envMap["DNF_LAUNCHER_TEST_KEEP"] != "keep-me" || envMap["DNF_LAUNCHER_TEST_EXTRA"] != "v" {
		t.Fatalf("environment keep/append mismatch: keep=%q extra=%q", envMap["DNF_LAUNCHER_TEST_KEEP"], envMap["DNF_LAUNCHER_TEST_EXTRA"])
	}
	if len(plan.EnvKeys) == 0 {
		t.Fatalf("EnvKeys empty")
	}
}

func TestBuildPlanRejectsBadPaths(t *testing.T) {
	root := testutil.TempDir(t)
	if _, err := BuildPlan(filepath.Join(root, "missing.exe"), nil, root, nil, 0, false); err == nil {
		t.Fatalf("expected missing exe error")
	}
	exe := filepath.Join(root, "DNF.exe")
	if err := os.WriteFile(exe, []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := BuildPlan(exe, nil, filepath.Join(root, "missing-dir"), nil, 0, false); err == nil {
		t.Fatalf("expected missing cwd error")
	}
}
