// playergateway exposes only player account APIs and release files. Database,
// SSH and management credentials never enter the player distribution.
package main

import (
	"context"
	"crypto/tls"
	"encoding/json"
	"errors"
	"flag"
	"io"
	"log"
	"mime"
	"net"
	"net/http"
	"net/http/httputil"
	"net/url"
	"os"
	"os/signal"
	"path/filepath"
	"regexp"
	"strings"
	"syscall"
	"time"

	"dnf90.local/gateway/internal/management"
	"dnf90.local/gateway/internal/modules/dnf/adminapi"
	"dnf90.local/gateway/internal/services/launcherhub"
)

type config struct {
	QQBotListen      string              `json:"qq_bot_listen,omitempty"`
	QQBotToken       string              `json:"qq_bot_token,omitempty"`
	ReleaseDir       string              `json:"release_dir"`
	Hub              *launcherhub.Config `json:"launcher_hub,omitempty"`
	ManagementFile   string              `json:"management_file,omitempty"`
	Management       *management.Config  `json:"management,omitempty"`
	Listen           string              `json:"listen"`
	Certificate      string              `json:"certificate"`
	Key              string              `json:"key"`
	Upstream         string              `json:"upstream"`
	ProxySecret      string              `json:"proxy_secret"`
	RegisterBindings string              `json:"register_bindings_file,omitempty"`
	BootstrapListen  string              `json:"bootstrap_listen"`
	BootstrapTarget  string              `json:"bootstrap_target"`
}

func loopbackListener(addr string) bool {
	h, _, err := net.SplitHostPort(addr)
	return err == nil && net.ParseIP(h).IsLoopback()
}

var releaseFile = regexp.MustCompile(`^/launcher/(settings\.json|release\.json|ServerS5A3-[0-9.]+\.zip|(?:PurpleMagic|MokeLauncher)\.exe(?:\.sha256)?|DNF90-Portable-[0-9]+\.[0-9]+\.[0-9]+\.exe(?:\.sha256)?)$`)

func handler(c config) http.Handler {
	return handlerWithHub(c, nil)
}

func handlerWithHub(c config, hub *launcherhub.Hub) http.Handler {
	u, err := url.Parse(c.Upstream)
	if err != nil {
		panic(err)
	}
	proxy := httputil.NewSingleHostReverseProxy(u)
	guard := newRegisterGuard(c.RegisterBindings)
	original := proxy.Director
	proxy.Director = func(r *http.Request) {
		original(r)
		ip := clientIP(r)
		r.Header.Del("X-Forwarded-For")
		r.Header.Del("Forwarded")
		r.Header.Del("Cookie")
		if r.URL.Path != "/api/assist" {
			r.Header.Del("Authorization")
		}
		r.Header.Del("X-DNF-GM-Admin-Command")
		r.Header.Del("X-Real-IP")
		r.Header.Set("X-Player-IP", ip)
		r.Header.Set("X-Player-Proxy-Key", c.ProxySecret)
	}
	proxy.ErrorHandler = func(w http.ResponseWriter, r *http.Request, err error) {
		http.Error(w, "service unavailable", http.StatusBadGateway)
	}
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("X-Content-Type-Options", "nosniff")
		w.Header().Set("Cache-Control", "no-store")
		if r.URL.RawQuery != "" || r.URL.ForceQuery || r.URL.RawPath != "" {
			http.NotFound(w, r)
			return
		}
		switch {
		case hub != nil && (strings.HasPrefix(r.URL.Path, "/launcher/v2/") || strings.HasPrefix(r.URL.Path, "/launcher/anticheat/v2/") || strings.HasPrefix(r.URL.Path, "/blobs/")):
			hub.PublicHandler().ServeHTTP(w, r)
		case r.Method == "POST" && (r.URL.Path == "/api/account/login" || r.URL.Path == "/api/account/register" || r.URL.Path == "/api/account/password" || r.URL.Path == "/api/account/binding-code" || r.URL.Path == "/api/diagnostics/context" || r.URL.Path == "/api/diagnostics/netcheck" || r.URL.Path == "/api/open/notice" || r.URL.Path == "/api/assist"):
			if r.URL.Path == "/api/account/register" {
				serveRegister(w, r, proxy, guard)
				return
			}
			r.Body = http.MaxBytesReader(w, r.Body, 4096)
			proxy.ServeHTTP(w, r)
		case r.Method == "GET" && r.URL.Path == "/api/status":
			proxy.ServeHTTP(w, r)
		case (r.Method == "GET" || r.Method == "HEAD") && c.ReleaseDir != "" && releaseFile.MatchString(r.URL.Path):
			path := filepath.Join(c.ReleaseDir, filepath.Base(r.URL.Path))
			info, err := os.Lstat(path)
			if err != nil || !info.Mode().IsRegular() {
				http.NotFound(w, r)
				return
			}
			if strings.HasSuffix(r.URL.Path, ".exe") {
				w.Header().Set("Content-Disposition", mime.FormatMediaType("attachment", map[string]string{"filename": "墨客登录器.exe"}))
			}
			http.ServeFile(w, r, path)
		default:
			http.NotFound(w, r)
		}
	})
}

func bootstrap(ctx context.Context, listen, target string) (net.Listener, error) {
	host, _, err := net.SplitHostPort(listen)
	if err != nil || net.ParseIP(host) == nil || !net.ParseIP(host).IsPrivate() {
		return nil, errors.New("bootstrap must bind a private address")
	}
	ln, err := net.Listen("tcp", listen)
	if err != nil {
		return nil, err
	}
	context.AfterFunc(ctx, func() { ln.Close() })
	slots := make(chan struct{}, 64)
	go func() {
		for {
			conn, err := ln.Accept()
			if err != nil {
				return
			}
			select {
			case slots <- struct{}{}:
				go func() {
					defer func() { <-slots }()
					defer conn.Close()
					stop := context.AfterFunc(ctx, func() { conn.Close() })
					defer stop()
					conn.SetDeadline(time.Now().Add(5 * time.Minute))
					remote, err := net.DialTimeout("tcp", target, 5*time.Second)
					if err != nil {
						return
					}
					defer remote.Close()
					stopRemote := context.AfterFunc(ctx, func() { remote.Close() })
					defer stopRemote()
					done := make(chan struct{})
					go func() { io.Copy(remote, conn); remote.(*net.TCPConn).CloseWrite(); close(done) }()
					io.Copy(conn, remote)
					conn.Close()
					<-done
				}()
			default:
				conn.Close()
			}
		}
	}()
	return ln, nil
}

func main() {
	path := flag.String("config", "gateway.json", "private deployment configuration")
	initSchema := flag.Bool("init-management-schema", false, "initialize additive management tables and exit")
	flag.Parse()
	raw, err := os.ReadFile(*path)
	if err != nil {
		log.Fatal(err)
	}
	var c config
	if err = json.Unmarshal(raw, &c); err != nil {
		log.Fatal(err)
	}
	resolveGatewayPaths(&c, filepath.Dir(*path))
	if c.ManagementFile != "" {
		if c.Management != nil {
			log.Fatal("duplicate management configuration")
		}
		name := c.ManagementFile
		if !filepath.IsAbs(name) {
			name = filepath.Join(filepath.Dir(*path), name)
		}
		data, e := os.ReadFile(name)
		if e != nil {
			log.Fatal(e)
		}
		c.Management = new(management.Config)
		if e = json.Unmarshal(data, c.Management); e != nil {
			log.Fatal(e)
		}
	}
	if c.ProxySecret == "" {
		c.ProxySecret = os.Getenv("DNFBRIDGE_PLAYER_PROXY_SECRET")
	}
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer cancel()
	if *initSchema {
		if c.Management == nil {
			log.Fatal("management configuration required")
		}
		if err = management.InitializeSchema(ctx, *c.Management); err != nil {
			log.Fatal(err)
		}
		log.Print("management schema ready")
		return
	}
	if err = runGateway(ctx, c); err != nil {
		log.Fatal(err)
	}
}

func privateHandler(hub http.Handler, module http.Handler, gmHub ...http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if strings.HasPrefix(r.URL.Path, "/api/internal/hub/") || strings.HasPrefix(r.URL.Path, "/api/v1/hub/") {
			if len(gmHub) > 0 && gmHub[0] != nil {
				gmHub[0].ServeHTTP(w, r)
			} else {
				http.NotFound(w, r)
			}
			return
		}
		if module != nil && (r.URL.Path == "/" || strings.HasPrefix(r.URL.Path, "/console/") || strings.HasPrefix(r.URL.Path, "/api/")) {
			module.ServeHTTP(w, r)
			return
		}
		if hub != nil {
			hub.ServeHTTP(w, r)
			return
		}
		http.NotFound(w, r)
	})
}

func runGateway(ctx context.Context, c config) error {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	if c.Listen == "" && c.Management == nil && c.Hub == nil {
		return errors.New("configure a player or management listener")
	}
	if c.Listen != "" && len(c.ProxySecret) < 32 {
		return errors.New("missing player proxy secret")
	}
	if c.Management != nil {
		if err := c.Management.Validate(); err != nil {
			return err
		}
		if c.Management.Listen == c.Listen {
			return errors.New("player and management listeners must differ")
		}
		if !loopbackListener(c.Management.Listen) {
			return errors.New("private management must bind to loopback")
		}
	}
	var tlsConfig *tls.Config
	if c.Listen != "" {
		u, err := url.Parse(c.Upstream)
		if err != nil || u.Scheme != "http" || !loopbackListener(u.Host) || u.User != nil || u.Path != "" || u.RawQuery != "" || u.Fragment != "" {
			return errors.New("account upstream must be a loopback HTTP origin")
		}
		if c.Certificate != "" || c.Key != "" || !loopbackListener(c.Listen) {
			certificate, e := tls.LoadX509KeyPair(c.Certificate, c.Key)
			if e != nil {
				return errors.New("public player gateway requires a TLS certificate and private key")
			}
			tlsConfig = &tls.Config{MinVersion: tls.VersionTLS12, Certificates: []tls.Certificate{certificate}}
		}
	}
	var err error
	var hub *launcherhub.Hub
	if c.Hub != nil {
		if !loopbackListener(c.Hub.AdminListen) || c.Hub.AdminListen == c.Listen {
			return errors.New("Hub management requires a separate loopback listener")
		}
		if c.Management != nil && c.Management.Listen != c.Hub.AdminListen {
			return errors.New("Hub and management must share the private listener")
		}
		if c.Hub.GMUpstream != "" {
			u, e := url.Parse(c.Hub.GMUpstream)
			if e != nil || !loopbackListener(u.Host) || u.RawQuery != "" || u.Fragment != "" {
				return errors.New("GM upstream must use a loopback endpoint")
			}
		}
		hub, err = launcherhub.New(*c.Hub)
		if err != nil {
			return errors.New("launcher Hub configuration invalid, check the profile, keys and publication state")
		}
	}
	var module *management.Module
	if c.Management != nil {
		module, err = management.Open(ctx, *c.Management, func(msg string, args ...any) { log.Println(append([]any{msg}, args...)...) })
		if err != nil {
			return err
		}
		defer module.Close()
	}
	if c.BootstrapListen != "" {
		listener, e := bootstrap(ctx, c.BootstrapListen, c.BootstrapTarget)
		if e != nil {
			return e
		}
		defer listener.Close()
	}
	var servers []*http.Server
	if c.Listen != "" {
		servers = append(servers, &http.Server{Addr: c.Listen, Handler: handlerWithHub(c, hub), ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 15 * time.Second, WriteTimeout: 6 * time.Hour, IdleTimeout: 30 * time.Second, MaxHeaderBytes: 8192, TLSConfig: tlsConfig})
	}
	if c.QQBotToken != "" && (c.Management == nil || c.QQBotToken == c.Management.ServiceToken || c.QQBotToken == c.Management.GameToken || c.QQBotToken == c.ProxySecret) {
		return errors.New("use an independent private QQ bot token")
	}
	if c.QQBotListen != "" {
		host, _, e := net.SplitHostPort(c.QQBotListen)
		ip := net.ParseIP(host)
		if e != nil || ip == nil || !ip.IsLoopback() || c.Management == nil || len(c.QQBotToken) < 32 {
			return errors.New("QQ bot listener requires loopback, management and a separate token")
		}
		client, e := adminapi.NewClient(c.Management.GameAPI, c.Management.GameToken)
		if e != nil {
			return e
		}
		servers = append(servers, &http.Server{Addr: c.QQBotListen, Handler: withQQBot(http.NotFoundHandler(), client, c.QQBotToken), ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 10 * time.Second, WriteTimeout: 10 * time.Second, MaxHeaderBytes: 4096})
	}
	var gmHub http.Handler
	if hub != nil && c.Management != nil && (c.Management.Catalog != nil || c.Management.Backend == "s5a9") {
		gmHub = hub.GMHandler(c.Management.ServiceToken, c.Management.PVFSHA256)
	} else if hub != nil && module != nil {
		gmHub = hub.ConsoleHandler(module.HubSessionGuard)
	}
	var admin http.Handler
	var api http.Handler
	var listen string
	if hub != nil {
		admin = hub.AdminHandler()
		listen = c.Hub.AdminListen
	}
	if module != nil {
		api = module.Handler
		if c.QQBotToken != "" {
			if len(c.QQBotToken) < 32 {
				return errors.New("QQ bot token requires at least 32 characters")
			}
			client, e := adminapi.NewClient(c.Management.GameAPI, c.Management.GameToken)
			if e != nil {
				return e
			}
			api = withQQBot(api, client, c.QQBotToken)
		}
		listen = c.Management.Listen
	}
	if listen != "" {
		servers = append(servers, &http.Server{Addr: listen, Handler: privateHandler(admin, api, gmHub), ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 15 * time.Minute, WriteTimeout: 2 * time.Minute, IdleTimeout: 30 * time.Second, MaxHeaderBytes: 8192})
	}
	errorsCh := make(chan error, len(servers))
	defer func() {
		for _, server := range servers {
			shutdown, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			if server.Shutdown(shutdown) != nil {
				server.Close()
			}
			cancel()
		}
	}()
	for _, server := range servers {
		go func() {
			if server.TLSConfig == nil {
				errorsCh <- server.ListenAndServe()
			} else {
				errorsCh <- server.ListenAndServeTLS("", "")
			}
		}()
	}
	select {
	case <-ctx.Done():
		return nil
	case err = <-errorsCh:
		if errors.Is(err, http.ErrServerClosed) {
			return nil
		}
		return errors.New("gateway listener stopped")
	}
}
