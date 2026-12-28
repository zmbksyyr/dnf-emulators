// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
package clientlogin

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/rand"
	"crypto/sha256"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// 分发配置（dfo-startup.dat）：
//
// 服主用 launchergen 后台工具把服务器地址加密进一个 .dll 外观的文件，
// 与 clientlogin.exe 放同一目录分发给玩家；登录器启动时自动解密读取，
// 玩家无需手动填写服务器地址即可外网访问。
//
// 文件布局：magic(8B) || nonce(12B) || AES-256-GCM(明文 JSON)。
//
// 安全边界说明：密钥常量同时编在生成器与登录器里，本机制是"防随手改"的混淆，
// 不是对抗逆向的强保护——目标是防止玩家用记事本改掉服务器地址导致连错服。

const (
	// ConfigDLLName 是分发配置文件名（.dll 外观降低玩家手动编辑的概率）。
	ConfigDLLName = "dfo-startup.dat"
	// configDLLMagic 是文件头标识，8 字节，用于快速识别与版本演进。
	configDLLMagic = "DFOCFG01"
	// configDLLKeyMaterial 派生 AES-256 密钥的原料；改动后新旧 DLL 互不兼容。
	configDLLKeyMaterial = "dfoplayer-clientlogin-distcfg-v1"
)

// DistributedConfig 是加密 DLL 里携带的内容。
type DistributedConfig struct {
	// Version 内容格式版本，当前固定 1。
	Version int `json:"v"`
	// ServerAddr 是 gmtool 监听地址，统一规整成 "http://host:port"。
	ServerAddr string `json:"server_addr"`
	// ServerName 可选的服名（便于服主区分多份分发包）。
	ServerName string `json:"server_name,omitempty"`
	// GeneratedAt 生成时间（RFC3339），仅作展示与排查参考。
	GeneratedAt string `json:"generated_at"`
}

// configDLLKey 从固定原料派生 32 字节 AES 密钥。
func configDLLKey() []byte {
	sum := sha256.Sum256([]byte(configDLLKeyMaterial))
	return sum[:]
}

// EncryptDistributedConfig 序列化并加密一份分发配置。
func EncryptDistributedConfig(cfg DistributedConfig) ([]byte, error) {
	if cfg.Version == 0 {
		cfg.Version = 1
	}
	if cfg.GeneratedAt == "" {
		cfg.GeneratedAt = time.Now().Format(time.RFC3339)
	}
	if strings.TrimSpace(cfg.ServerAddr) == "" {
		return nil, errors.New("服务器地址不能为空")
	}
	plain, err := json.Marshal(cfg)
	if err != nil {
		return nil, err
	}
	block, err := aes.NewCipher(configDLLKey())
	if err != nil {
		return nil, err
	}
	gcm, err := cipher.NewGCM(block)
	if err != nil {
		return nil, err
	}
	nonce := make([]byte, gcm.NonceSize())
	if _, err := rand.Read(nonce); err != nil {
		return nil, err
	}
	out := make([]byte, 0, len(configDLLMagic)+len(nonce)+len(plain)+gcm.Overhead())
	out = append(out, configDLLMagic...)
	out = append(out, nonce...)
	out = gcm.Seal(out, nonce, plain, nil)
	return out, nil
}

// DecryptDistributedConfig 解密一份分发配置；魔数/密文/标签任一不符都报错。
func DecryptDistributedConfig(data []byte) (*DistributedConfig, error) {
	if len(data) < len(configDLLMagic) || string(data[:len(configDLLMagic)]) != configDLLMagic {
		return nil, errors.New("不是有效的分发配置文件（魔数不符）")
	}
	data = data[len(configDLLMagic):]
	block, err := aes.NewCipher(configDLLKey())
	if err != nil {
		return nil, err
	}
	gcm, err := cipher.NewGCM(block)
	if err != nil {
		return nil, err
	}
	if len(data) < gcm.NonceSize() {
		return nil, errors.New("分发配置文件长度不足")
	}
	nonce, cipherText := data[:gcm.NonceSize()], data[gcm.NonceSize():]
	plain, err := gcm.Open(nil, nonce, cipherText, nil)
	if err != nil {
		return nil, errors.New("分发配置解密失败（文件可能被篡改或密钥不匹配）")
	}
	var cfg DistributedConfig
	if err := json.Unmarshal(plain, &cfg); err != nil {
		return nil, fmt.Errorf("分发配置格式错误：%w", err)
	}
	if cfg.Version != 1 {
		return nil, fmt.Errorf("不支持的分发配置版本：%d", cfg.Version)
	}
	return &cfg, nil
}

// WriteDistributedConfig 加密并写入 <dir>/dfo-startup.dat，返回完整路径。
func WriteDistributedConfig(dir string, cfg DistributedConfig) (string, error) {
	data, err := EncryptDistributedConfig(cfg)
	if err != nil {
		return "", err
	}
	path := filepath.Join(dir, ConfigDLLName)
	if err := os.WriteFile(path, data, 0o644); err != nil {
		return "", fmt.Errorf("写入 %s 失败：%w", ConfigDLLName, err)
	}
	return path, nil
}

// LoadDistributedConfig 读取 <dir>/dfo-startup.dat。
// 文件不存在返回 (nil, nil)；存在但损坏返回错误，调用方决定是否兜底。
func LoadDistributedConfig(dir string) (*DistributedConfig, error) {
	path := filepath.Join(dir, ConfigDLLName)
	data, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	return DecryptDistributedConfig(data)
}

// NormalizeServerAddr 把用户随手填的主机/端口规整成 "http://host:port"。
// 容忍粘贴进来的 http(s):// 前缀、末尾斜杠，以及 "host:port" 写在一起的形式
//（此时以主机里的端口为准，port 参数被忽略）。
func NormalizeServerAddr(host, port string) (string, error) {
	host = strings.TrimSpace(host)
	port = strings.TrimSpace(port)
	if host == "" {
		return "", errors.New("请输入服务器 IP 或域名")
	}
	if i := strings.Index(host, "://"); i >= 0 {
		host = host[i+3:]
	}
	host = strings.TrimRight(host, "/")
	if h, p, err := splitHostPortLoose(host); err == nil && p != "" {
		host, port = h, p
	}
	if host == "" {
		return "", errors.New("服务器主机不能为空")
	}
	if strings.ContainsAny(host, " \t\r\n") {
		return "", errors.New("服务器主机不能包含空白字符")
	}
	if port == "" {
		port = "8090"
	}
	n, err := parsePort(port)
	if err != nil {
		return "", err
	}
	return fmt.Sprintf("http://%s:%d", host, n), nil
}

// splitHostPortLoose 是 net.SplitHostPort 的宽松版：只处理 "host:port"（单冒号）形式，
// IPv6 等复杂形式不支持（分发配置面向公网 IPv4/域名，够用了）。
func splitHostPortLoose(s string) (string, string, error) {
	i := strings.LastIndex(s, ":")
	if i < 0 {
		return s, "", nil
	}
	return s[:i], s[i+1:], nil
}

func parsePort(s string) (int, error) {
	n := 0
	for _, r := range s {
		if r < '0' || r > '9' {
			return 0, errors.New("端口必须是 1-65535 的数字")
		}
		n = n*10 + int(r-'0')
		if n > 65535 {
			return 0, errors.New("端口必须是 1-65535 的数字")
		}
	}
	if n < 1 {
		return 0, errors.New("端口必须是 1-65535 的数字")
	}
	return n, nil
}
