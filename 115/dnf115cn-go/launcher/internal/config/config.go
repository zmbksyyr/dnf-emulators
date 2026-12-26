package config

import (
	"bytes"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

const (
	SchemaVersion = 1

	ChannelModeNativeArgs      = "native-args"
	ChannelModeServerDirectory = "server-directory"
	ChannelModeClientConfig    = "client-config"

	LoginModePassthrough = "passthrough"
	LoginModeProxyDLL    = "proxy-dll"

	PrimaryForceModeExternalWrite = "external-write"

	RenderModeD3D11 = "d3d11"
	RenderModeD3D9  = "d3d9"
)

type Config struct {
	SchemaVersion int                `json:"schemaVersion"`
	Client        ClientConfig       `json:"client"`
	Server        ServerConfig       `json:"server"`
	Channel       ChannelConfig      `json:"channel"`
	PrimaryForce  PrimaryForceConfig `json:"primaryForce"`
	Account       AccountConfig      `json:"account"`
	Render        RenderConfig       `json:"render"`
	LoginInfo     LoginInfoConfig    `json:"loginInfo"`
	Logging       LoggingConfig      `json:"logging"`
	UI            UIConfig           `json:"ui"`

	ConfigPath string `json:"-"`
	ConfigDir  string `json:"-"`
}

type ClientConfig struct {
	Dir            string            `json:"dir"`
	Exe            string            `json:"exe"`
	Args           []string          `json:"args"`
	ExtraArgs      []string          `json:"extraArgs"`
	Env            map[string]string `json:"env"`
	TimeoutSeconds int               `json:"timeoutSeconds"`
	KillOnTimeout  bool              `json:"killOnTimeout"`
}

type ServerConfig struct {
	Host            string `json:"host"`
	ChannelPort     int    `json:"channelPort"`
	GamePort        int    `json:"gamePort"`
	ChannelPortBase int    `json:"channelPortBase"`
	CheckTCP        bool   `json:"checkTcp"`
	ProbeTimeoutMs  int    `json:"probeTimeoutMs"`

	// One-click server control (v2). All values are configured; when Enabled
	// is false the launcher never starts a server by itself.
	Enabled             bool     `json:"enabled"`
	ExePath             string   `json:"exePath"`
	ExpectedExeSize     int64    `json:"expectedExeSize"`
	ExpectedExeSHA256   string   `json:"expectedExeSha256"`
	Cwd                 string   `json:"cwd"`
	Args                []string `json:"args"`
	RunDir              string   `json:"runDir"`
	DataDir             string   `json:"dataDir"`
	DatabaseFile        string   `json:"databaseFile"`
	SeedDatabaseFrom    string   `json:"seedDatabaseFrom"`
	ChannelConfigSource string   `json:"channelConfigSource"`
	ScriptFixtureSource string   `json:"scriptFixtureSource"`
	Seconds             int      `json:"seconds"`
	ReadyTimeoutMs      int      `json:"readyTimeoutMs"`
	KeepServerOnExit    bool     `json:"keepServerOnExit"`
	MaxBackups          int      `json:"maxBackups"`
}

type ChannelConfig struct {
	Mode            string `json:"mode"`
	ServerID        int    `json:"serverId"`
	ChannelID       int    `json:"channelId"`
	Name            string `json:"name"`
	OnlineType      int    `json:"onlineType"`
	Host            string `json:"host"`
	Port            int    `json:"port"`
	DirectoryConfig string `json:"directoryConfig,omitempty"`
}

type AccountConfig struct {
	Name         string `json:"name"`
	RememberName bool   `json:"rememberName"`
}

// PrimaryForceConfig describes the external write of the DNF primary-channel
// globals (flag / ip / port). Every offset and value is configured here; the
// business code never hard-codes RVAs.
type PrimaryForceConfig struct {
	Enabled           bool   `json:"enabled"`
	Mode              string `json:"mode"`
	ExpectedExeSize   int64  `json:"expectedExeSize"`
	ExpectedExeSHA256 string `json:"expectedExeSha256"`
	FlagRVA           string `json:"flagRva"`
	FlagValue         int    `json:"flagValue"`
	IpRVA             string `json:"ipRva"`
	IpValue           string `json:"ipValue"`
	PortRVA           string `json:"portRva"`
	PortValue         int    `json:"portValue"`
	RetryIntervalMs   int    `json:"retryIntervalMs"`
	TimeoutMs         int    `json:"timeoutMs"`
	ReadBack          bool   `json:"readBack"`
}

// PrimaryForceValues is the parsed, width-checked form of PrimaryForceConfig.
type PrimaryForceValues struct {
	FlagRVA         uint64
	FlagValue       uint8
	IpRVA           uint64
	IpValue         uint32
	PortRVA         uint64
	PortValue       uint16
	RetryIntervalMs int
	TimeoutMs       int
	ReadBack        bool
}

func parseConfigUint(field, raw string, bits int) (uint64, error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return 0, fmt.Errorf("%s is required", field)
	}
	base := 10
	if strings.HasPrefix(s, "0x") || strings.HasPrefix(s, "0X") {
		s = s[2:]
		base = 16
	}
	if s == "" {
		return 0, fmt.Errorf("%s has no digits: %q", field, raw)
	}
	v, err := strconv.ParseUint(s, base, bits)
	if err != nil {
		return 0, fmt.Errorf("%s must be a %d-bit unsigned integer, got %q: %w", field, bits, raw, err)
	}
	return v, nil
}

// Values parses and validates all primaryForce fields for an enabled block.
func (p PrimaryForceConfig) Values() (PrimaryForceValues, error) {
	var out PrimaryForceValues
	if p.Mode != PrimaryForceModeExternalWrite {
		return out, fmt.Errorf("primaryForce.mode must be %q, got %q", PrimaryForceModeExternalWrite, p.Mode)
	}
	if p.ExpectedExeSize <= 0 {
		return out, fmt.Errorf("primaryForce.expectedExeSize must be > 0, got %d", p.ExpectedExeSize)
	}
	if err := validateSHA256Hex("primaryForce.expectedExeSha256", p.ExpectedExeSHA256); err != nil {
		return out, err
	}
	flagRVA, err := parseConfigUint("primaryForce.flagRva", p.FlagRVA, 64)
	if err != nil {
		return out, err
	}
	ipRVA, err := parseConfigUint("primaryForce.ipRva", p.IpRVA, 64)
	if err != nil {
		return out, err
	}
	portRVA, err := parseConfigUint("primaryForce.portRva", p.PortRVA, 64)
	if err != nil {
		return out, err
	}
	if flagRVA == 0 || ipRVA == 0 || portRVA == 0 {
		return out, errors.New("primaryForce RVA fields must be non-zero")
	}
	if flagRVA > ^uint64(0)-1 || ipRVA > ^uint64(0)-4 || portRVA > ^uint64(0)-2 {
		return out, errors.New("primaryForce RVA overflows 64-bit address space")
	}
	if p.FlagValue < 0 || p.FlagValue > 255 {
		return out, fmt.Errorf("primaryForce.flagValue must be 0..255, got %d", p.FlagValue)
	}
	ipValue64, err := parseConfigUint("primaryForce.ipValue", p.IpValue, 32)
	if err != nil {
		return out, err
	}
	if p.PortValue < 1 || p.PortValue > 65535 {
		return out, fmt.Errorf("primaryForce.portValue must be 1..65535, got %d", p.PortValue)
	}
	if p.RetryIntervalMs < 10 || p.RetryIntervalMs > 60000 {
		return out, fmt.Errorf("primaryForce.retryIntervalMs must be 10..60000, got %d", p.RetryIntervalMs)
	}
	if p.TimeoutMs < 100 || p.TimeoutMs > 300000 {
		return out, fmt.Errorf("primaryForce.timeoutMs must be 100..300000, got %d", p.TimeoutMs)
	}
	if p.TimeoutMs < p.RetryIntervalMs {
		return out, fmt.Errorf("primaryForce.timeoutMs (%d) must be >= retryIntervalMs (%d)", p.TimeoutMs, p.RetryIntervalMs)
	}
	out = PrimaryForceValues{
		FlagRVA:         flagRVA,
		FlagValue:       uint8(p.FlagValue),
		IpRVA:           ipRVA,
		IpValue:         uint32(ipValue64),
		PortRVA:         portRVA,
		PortValue:       uint16(p.PortValue),
		RetryIntervalMs: p.RetryIntervalMs,
		TimeoutMs:       p.TimeoutMs,
		ReadBack:        p.ReadBack,
	}
	return out, nil
}

// ExpectedExeSHA256Normalized returns the configured hash in lower-case hex.
func (p PrimaryForceConfig) ExpectedExeSHA256Normalized() string {
	return strings.ToLower(strings.TrimSpace(p.ExpectedExeSHA256))
}

func validateSHA256Hex(field, raw string) error {
	s := strings.TrimSpace(raw)
	if len(s) != 64 {
		return fmt.Errorf("%s must be 64 hex characters, got %d", field, len(s))
	}
	if _, err := hex.DecodeString(s); err != nil {
		return fmt.Errorf("%s must be hex: %w", field, err)
	}
	return nil
}

type RenderConfig struct {
	Mode string `json:"mode"`
}

// ParseRenderMode validates and canonicalizes render.mode. The old launcher
// kernel normalizes anything other than "d3d9" to "d3d11", but this launcher
// deliberately rejects unknown values so typos cannot silently select D3D11.
func ParseRenderMode(raw string) (string, error) {
	mode := strings.ToLower(strings.TrimSpace(raw))
	switch mode {
	case RenderModeD3D11, RenderModeD3D9:
		return mode, nil
	default:
		return "", fmt.Errorf("render.mode must be %q or %q, got %q", RenderModeD3D11, RenderModeD3D9, raw)
	}
}

// RenderArgForMode returns the DNF command-line flag proven from the old
// launcher kernel (dnf115_launch_kernel.dll): GameArguments concatenates
// "--" + normalized RenderMode + "=1".
func RenderArgForMode(mode string) string {
	if strings.EqualFold(strings.TrimSpace(mode), RenderModeD3D9) {
		return "--d3d9=1"
	}
	return "--d3d11=1"
}

func isRenderFlag(arg string) bool {
	lower := strings.ToLower(strings.TrimSpace(arg))
	return strings.HasPrefix(lower, "--d3d11=") || strings.HasPrefix(lower, "--d3d9=")
}

type LoginInfoConfig struct {
	Mode     string `json:"mode"`
	JSONFile string `json:"jsonFile"`
	MaxBytes int    `json:"maxBytes"`
	ProxyDLL string `json:"proxyDll,omitempty"`
}

type LoggingConfig struct {
	EventsPath string `json:"eventsPath"`
}

type UIConfig struct {
	ErrorDialog bool   `json:"errorDialog"`
	AccountFile string `json:"accountFile,omitempty"`
}

// DiscoverConfigPath chooses the configuration file. Precedence:
// --config, DNF_LAUNCHER_CONFIG, <exeDir>\configs\launcher.json,
// <exeDir>\..\configs\launcher.json.
func DiscoverConfigPath(override, exePath string) (string, error) {
	if override != "" {
		return filepath.Abs(override)
	}
	if envPath := strings.TrimSpace(os.Getenv("DNF_LAUNCHER_CONFIG")); envPath != "" {
		return filepath.Abs(envPath)
	}
	exeDir := filepath.Dir(exePath)
	candidates := []string{
		filepath.Join(exeDir, "configs", "launcher.json"),
		filepath.Join(exeDir, "..", "configs", "launcher.json"),
	}
	for _, candidate := range candidates {
		abs, err := filepath.Abs(candidate)
		if err != nil {
			continue
		}
		if st, err := os.Stat(abs); err == nil && !st.IsDir() {
			return abs, nil
		}
	}
	return "", fmt.Errorf("launcher.json not found; checked %s and %s (use --config or DNF_LAUNCHER_CONFIG)", candidates[0], candidates[1])
}

func Load(path string) (*Config, error) {
	abs, err := filepath.Abs(path)
	if err != nil {
		return nil, fmt.Errorf("resolve config path: %w", err)
	}
	raw, err := os.ReadFile(abs)
	if err != nil {
		return nil, fmt.Errorf("read config %s: %w", abs, err)
	}
	raw = bytes.TrimPrefix(raw, []byte{0xEF, 0xBB, 0xBF})

	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.DisallowUnknownFields()
	var cfg Config
	if err := dec.Decode(&cfg); err != nil {
		return nil, fmt.Errorf("parse config %s: %w", abs, err)
	}
	if err := requireJSONEOF(dec); err != nil {
		return nil, fmt.Errorf("parse config %s: %w", abs, err)
	}
	cfg.ConfigPath = abs
	cfg.ConfigDir = filepath.Dir(abs)
	if err := cfg.resolvePaths(); err != nil {
		return nil, err
	}
	if err := cfg.Validate(); err != nil {
		return nil, err
	}
	return &cfg, nil
}

func requireJSONEOF(dec *json.Decoder) error {
	var extra any
	err := dec.Decode(&extra)
	if errors.Is(err, io.EOF) {
		return nil
	}
	if err == nil {
		return errors.New("unexpected trailing JSON value")
	}
	return err
}

func (c *Config) resolvePaths() error {
	if strings.TrimSpace(c.Client.Dir) == "" {
		return errors.New("client.dir is required")
	}
	clientDir, err := resolvePath(c.ConfigDir, c.Client.Dir)
	if err != nil {
		return fmt.Errorf("client.dir: %w", err)
	}
	c.Client.Dir = clientDir

	if strings.TrimSpace(c.LoginInfo.JSONFile) == "" {
		return errors.New("loginInfo.jsonFile is required")
	}
	loginFile, err := resolvePath(c.ConfigDir, c.LoginInfo.JSONFile)
	if err != nil {
		return fmt.Errorf("loginInfo.jsonFile: %w", err)
	}
	c.LoginInfo.JSONFile = loginFile

	if strings.TrimSpace(c.Logging.EventsPath) == "" {
		return errors.New("logging.eventsPath is required")
	}
	eventsPath, err := resolvePath(c.ConfigDir, c.Logging.EventsPath)
	if err != nil {
		return fmt.Errorf("logging.eventsPath: %w", err)
	}
	c.Logging.EventsPath = eventsPath

	if strings.TrimSpace(c.Channel.DirectoryConfig) != "" {
		dirCfg, err := resolvePath(c.ConfigDir, c.Channel.DirectoryConfig)
		if err != nil {
			return fmt.Errorf("channel.directoryConfig: %w", err)
		}
		c.Channel.DirectoryConfig = dirCfg
	}
	if strings.TrimSpace(c.LoginInfo.ProxyDLL) != "" {
		proxy, err := resolvePath(c.ConfigDir, c.LoginInfo.ProxyDLL)
		if err != nil {
			return fmt.Errorf("loginInfo.proxyDll: %w", err)
		}
		c.LoginInfo.ProxyDLL = proxy
	}
	if strings.TrimSpace(c.UI.AccountFile) == "" {
		c.UI.AccountFile = filepath.Join(c.ConfigDir, "account.json")
	} else {
		accountFile, err := resolvePath(c.ConfigDir, c.UI.AccountFile)
		if err != nil {
			return fmt.Errorf("ui.accountFile: %w", err)
		}
		c.UI.AccountFile = accountFile
	}
	serverPaths := []struct {
		name  string
		value *string
	}{
		{"server.exePath", &c.Server.ExePath},
		{"server.cwd", &c.Server.Cwd},
		{"server.runDir", &c.Server.RunDir},
		{"server.dataDir", &c.Server.DataDir},
		{"server.databaseFile", &c.Server.DatabaseFile},
		{"server.seedDatabaseFrom", &c.Server.SeedDatabaseFrom},
		{"server.channelConfigSource", &c.Server.ChannelConfigSource},
		{"server.scriptFixtureSource", &c.Server.ScriptFixtureSource},
	}
	for _, item := range serverPaths {
		if strings.TrimSpace(*item.value) == "" {
			continue
		}
		resolved, err := resolvePath(c.ConfigDir, *item.value)
		if err != nil {
			return fmt.Errorf("%s: %w", item.name, err)
		}
		*item.value = resolved
	}
	return nil
}

func resolvePath(baseDir, value string) (string, error) {
	value = strings.TrimSpace(value)
	if filepath.IsAbs(value) {
		return filepath.Clean(value), nil
	}
	abs, err := filepath.Abs(filepath.Join(baseDir, value))
	if err != nil {
		return "", err
	}
	return filepath.Clean(abs), nil
}

func (c *Config) Validate() error {
	if c.SchemaVersion != SchemaVersion {
		return fmt.Errorf("schemaVersion must be %d, got %d", SchemaVersion, c.SchemaVersion)
	}
	if err := c.validateClient(); err != nil {
		return err
	}
	if err := c.validateServer(); err != nil {
		return err
	}
	if err := c.validateChannel(); err != nil {
		return err
	}
	if err := c.validatePrimaryForce(); err != nil {
		return err
	}
	if err := c.validateLoginInfo(); err != nil {
		return err
	}
	if err := c.validateRender(); err != nil {
		return err
	}
	if strings.TrimSpace(c.Logging.EventsPath) == "" {
		return errors.New("logging.eventsPath is required")
	}
	return nil
}

func (c *Config) validateClient() error {
	if strings.TrimSpace(c.Client.Dir) == "" {
		return errors.New("client.dir is required")
	}
	st, err := os.Stat(c.Client.Dir)
	if err != nil {
		return fmt.Errorf("client.dir %s: %w", c.Client.Dir, err)
	}
	if !st.IsDir() {
		return fmt.Errorf("client.dir is not a directory: %s", c.Client.Dir)
	}
	exe := strings.TrimSpace(c.Client.Exe)
	if exe == "" {
		return errors.New("client.exe is required")
	}
	if filepath.IsAbs(exe) {
		return errors.New("client.exe must be relative to client.dir")
	}
	cleanExe := filepath.Clean(exe)
	if cleanExe == "." || cleanExe == ".." || strings.HasPrefix(cleanExe, ".."+string(filepath.Separator)) {
		return fmt.Errorf("client.exe must stay inside client.dir: %s", exe)
	}
	exePath := filepath.Join(c.Client.Dir, cleanExe)
	exeStat, err := os.Stat(exePath)
	if err != nil {
		return fmt.Errorf("client executable %s: %w", exePath, err)
	}
	if exeStat.IsDir() {
		return fmt.Errorf("client executable is a directory: %s", exePath)
	}
	for i, arg := range c.Client.Args {
		if arg == "" {
			return fmt.Errorf("client.args[%d] is empty", i)
		}
	}
	for i, arg := range c.Client.ExtraArgs {
		if arg == "" {
			return fmt.Errorf("client.extraArgs[%d] is empty", i)
		}
	}
	if c.Client.TimeoutSeconds < 0 {
		return errors.New("client.timeoutSeconds must be >= 0")
	}
	if c.Client.TimeoutSeconds == 0 && c.Client.KillOnTimeout {
		return errors.New("client.killOnTimeout requires client.timeoutSeconds > 0")
	}
	for key, value := range c.Client.Env {
		if strings.TrimSpace(key) == "" || strings.Contains(key, "=") || strings.ContainsRune(key, 0) {
			return fmt.Errorf("client.env contains invalid key %q", key)
		}
		if strings.ContainsRune(value, 0) {
			return fmt.Errorf("client.env[%s] contains NUL", key)
		}
	}
	c.Client.Exe = cleanExe
	return nil
}

func (c *Config) validateServer() error {
	if err := validateLoopbackHost("server.host", c.Server.Host); err != nil {
		return err
	}
	if err := validatePort("server.channelPort", c.Server.ChannelPort); err != nil {
		return err
	}
	if err := validatePort("server.gamePort", c.Server.GamePort); err != nil {
		return err
	}
	if c.Server.ChannelPortBase != 0 && (c.Server.ChannelPortBase < 1024 || c.Server.ChannelPortBase > 65535) {
		return fmt.Errorf("server.channelPortBase must be 0 or 1024..65535, got %d", c.Server.ChannelPortBase)
	}
	if c.Server.ProbeTimeoutMs < 100 || c.Server.ProbeTimeoutMs > 30000 {
		return fmt.Errorf("server.probeTimeoutMs must be 100..30000, got %d", c.Server.ProbeTimeoutMs)
	}
	return c.validateServerAuto()
}

func (c *Config) validateServerAuto() error {
	s := c.Server
	if !s.Enabled {
		return nil
	}
	if strings.TrimSpace(s.ExePath) == "" {
		return errors.New("server.exePath is required when server.enabled=true")
	}
	st, err := os.Stat(s.ExePath)
	if err != nil {
		return fmt.Errorf("server.exePath %s: %w", s.ExePath, err)
	}
	if st.IsDir() {
		return fmt.Errorf("server.exePath is a directory: %s", s.ExePath)
	}
	if s.ExpectedExeSize < 0 {
		return fmt.Errorf("server.expectedExeSize must be >= 0, got %d", s.ExpectedExeSize)
	}
	if strings.TrimSpace(s.ExpectedExeSHA256) != "" {
		if err := validateSHA256Hex("server.expectedExeSha256", s.ExpectedExeSHA256); err != nil {
			return err
		}
	}
	if strings.TrimSpace(s.Cwd) != "" {
		cwdStat, err := os.Stat(s.Cwd)
		if err != nil {
			return fmt.Errorf("server.cwd %s: %w", s.Cwd, err)
		}
		if !cwdStat.IsDir() {
			return fmt.Errorf("server.cwd is not a directory: %s", s.Cwd)
		}
	}
	if len(s.Args) < 2 || len(s.Args)%2 != 0 {
		return fmt.Errorf("server.args must contain flag/value pairs (even count >= 2), got %d", len(s.Args))
	}
	for i, arg := range s.Args {
		if arg == "" {
			return fmt.Errorf("server.args[%d] is empty", i)
		}
	}
	if strings.TrimSpace(s.RunDir) == "" {
		return errors.New("server.runDir is required when server.enabled=true")
	}
	if strings.TrimSpace(s.DataDir) == "" {
		return errors.New("server.dataDir is required when server.enabled=true")
	}
	if strings.TrimSpace(s.DatabaseFile) == "" {
		return errors.New("server.databaseFile is required when server.enabled=true")
	}
	if s.Seconds < 1 || s.Seconds > 900 {
		return fmt.Errorf("server.seconds must be 1..900, got %d", s.Seconds)
	}
	if s.ReadyTimeoutMs < 100 || s.ReadyTimeoutMs > 300000 {
		return fmt.Errorf("server.readyTimeoutMs must be 100..300000, got %d", s.ReadyTimeoutMs)
	}
	if s.MaxBackups < 0 || s.MaxBackups > 20 {
		return fmt.Errorf("server.maxBackups must be 0..20, got %d", s.MaxBackups)
	}
	if strings.TrimSpace(s.ChannelConfigSource) == "" {
		return errors.New("server.channelConfigSource is required when server.enabled=true")
	}
	if err := requireRegularFile("server.channelConfigSource", s.ChannelConfigSource); err != nil {
		return err
	}
	if strings.TrimSpace(s.ScriptFixtureSource) == "" {
		return errors.New("server.scriptFixtureSource is required when server.enabled=true")
	}
	if err := requireRegularFile("server.scriptFixtureSource", s.ScriptFixtureSource); err != nil {
		return err
	}
	if strings.TrimSpace(s.SeedDatabaseFrom) != "" {
		if err := requireRegularFile("server.seedDatabaseFrom", s.SeedDatabaseFrom); err != nil {
			return err
		}
	}
	return nil
}

func requireRegularFile(field, path string) error {
	st, err := os.Stat(path)
	if err != nil {
		return fmt.Errorf("%s %s: %w", field, path, err)
	}
	if st.IsDir() {
		return fmt.Errorf("%s is a directory: %s", field, path)
	}
	return nil
}

func (c *Config) validateChannel() error {
	switch c.Channel.Mode {
	case ChannelModeNativeArgs, ChannelModeServerDirectory, ChannelModeClientConfig:
	default:
		return fmt.Errorf("channel.mode must be %q, %q or %q, got %q", ChannelModeNativeArgs, ChannelModeServerDirectory, ChannelModeClientConfig, c.Channel.Mode)
	}
	if c.Channel.ServerID <= 0 {
		return errors.New("channel.serverId must be > 0")
	}
	if c.Channel.ChannelID <= 0 {
		return errors.New("channel.channelId must be > 0")
	}
	if strings.TrimSpace(c.Channel.Name) == "" {
		return errors.New("channel.name is required")
	}
	if c.Channel.OnlineType < 0 || c.Channel.OnlineType > 255 {
		return fmt.Errorf("channel.onlineType must be 0..255, got %d", c.Channel.OnlineType)
	}
	if err := validateLoopbackHost("channel.host", c.Channel.Host); err != nil {
		return err
	}
	if err := validatePort("channel.port", c.Channel.Port); err != nil {
		return err
	}
	if c.Channel.Mode == ChannelModeServerDirectory && strings.TrimSpace(c.Channel.DirectoryConfig) == "" {
		return errors.New("channel.directoryConfig is required when channel.mode=server-directory")
	}
	return nil
}

func (c *Config) validateRender() error {
	mode, err := ParseRenderMode(c.Render.Mode)
	if err != nil {
		return err
	}
	c.Render.Mode = mode
	return nil
}

func (c *Config) validatePrimaryForce() error {
	if !c.PrimaryForce.Enabled {
		return nil
	}
	_, err := c.PrimaryForce.Values()
	return err
}

func (c *Config) validateLoginInfo() error {
	switch c.LoginInfo.Mode {
	case LoginModePassthrough, LoginModeProxyDLL:
	default:
		return fmt.Errorf("loginInfo.mode must be %q or %q, got %q", LoginModePassthrough, LoginModeProxyDLL, c.LoginInfo.Mode)
	}
	if strings.TrimSpace(c.LoginInfo.JSONFile) == "" {
		return errors.New("loginInfo.jsonFile is required")
	}
	if c.LoginInfo.MaxBytes < 256 || c.LoginInfo.MaxBytes > 4096 {
		return fmt.Errorf("loginInfo.maxBytes must be 256..4096, got %d", c.LoginInfo.MaxBytes)
	}
	if c.LoginInfo.Mode == LoginModeProxyDLL && strings.TrimSpace(c.LoginInfo.ProxyDLL) == "" {
		return errors.New("loginInfo.proxyDll is required when loginInfo.mode=proxy-dll")
	}
	return nil
}

func validateLoopbackHost(field, host string) error {
	if strings.TrimSpace(host) == "" {
		return fmt.Errorf("%s is required", field)
	}
	ip := net.ParseIP(strings.TrimSpace(host))
	if ip == nil || !ip.IsLoopback() {
		return fmt.Errorf("%s must be a loopback IP address, got %q", field, host)
	}
	if ip.To4() == nil {
		return fmt.Errorf("%s must be an IPv4 loopback address, got %q", field, host)
	}
	return nil
}

func validatePort(field string, port int) error {
	if port < 1 || port > 65535 {
		return fmt.Errorf("%s must be 1..65535, got %d", field, port)
	}
	return nil
}

// ClientExecutable returns the absolute client executable path.
func (c *Config) ClientExecutable() string {
	return filepath.Join(c.Client.Dir, c.Client.Exe)
}

// EffectiveArgs returns configured base args followed by extra args (without
// the render flag derived from render.mode).
func (c *Config) EffectiveArgs() []string {
	args := make([]string, 0, len(c.Client.Args)+len(c.Client.ExtraArgs))
	args = append(args, c.Client.Args...)
	args = append(args, c.Client.ExtraArgs...)
	return args
}

// EffectiveArgsForMode is EffectiveArgs with a per-launch render mode override
// (used by the GUI's DX11/DX9 selector and CLI --render-mode). Any render flag
// already present in client.args/extraArgs is removed first so exactly one
// --d3d11=1 or --d3d9=1 reaches DNF.exe.
func (c *Config) EffectiveArgsForMode(mode string) ([]string, error) {
	normalized, err := ParseRenderMode(mode)
	if err != nil {
		return nil, err
	}
	args := make([]string, 0, len(c.Client.Args)+len(c.Client.ExtraArgs)+1)
	for _, arg := range c.Client.Args {
		if isRenderFlag(arg) {
			continue
		}
		args = append(args, arg)
	}
	for _, arg := range c.Client.ExtraArgs {
		if isRenderFlag(arg) {
			continue
		}
		args = append(args, arg)
	}
	args = append(args, RenderArgForMode(normalized))
	return args, nil
}
