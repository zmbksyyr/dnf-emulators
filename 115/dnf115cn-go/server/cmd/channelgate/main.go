// Command channelgate is a bounded local loopback channel responder for
// DNF 56.5.15.0 bring-up. It reuses the existing internal/channel protocol
// implementation and records raw request/response hex without touching the
// legacy cmd/channelprobe server path.
package main

import (
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"dnflocal/internal/channel"
)

const (
	defaultConfig  = "configs/channel.json"
	defaultListen  = "127.0.0.1:39400"
	defaultGame    = "127.0.0.1:39401"
	defaultSeconds = 120
	maxSeconds     = 900
	defaultMaxConn = 16
	maxConnections = 256
)

type options struct {
	config              string
	listen              string
	advertiseGame       string
	out                 string
	seconds             int
	maxConn             int
	lingerSeconds       int
	legacyFixtures      string
	legacyPreservePorts bool
}

type recorder struct {
	mu  sync.Mutex
	out io.Writer
}

func (r *recorder) emit(event map[string]any) {
	event["time"] = time.Now().UTC().Format(time.RFC3339Nano)
	raw, err := json.Marshal(event)
	if err != nil {
		return
	}
	r.mu.Lock()
	_, _ = r.out.Write(append(raw, '\n'))
	r.mu.Unlock()
}

type tapConn struct {
	net.Conn
	id        int
	rec       *recorder
	holdClose bool
}

func (c *tapConn) Close() error {
	if c.holdClose {
		return nil
	}
	return c.Conn.Close()
}

func (c *tapConn) Read(p []byte) (int, error) {
	n, err := c.Conn.Read(p)
	if n > 0 {
		c.rec.emit(map[string]any{
			"event": "channel_recv_hex", "connection": c.id, "bytes": n, "hex": hex.EncodeToString(p[:n]),
		})
	}
	return n, err
}

func (c *tapConn) Write(p []byte) (int, error) {
	n, err := c.Conn.Write(p)
	if n > 0 {
		c.rec.emit(map[string]any{
			"event": "channel_send_hex", "connection": c.id, "bytes": n, "hex": hex.EncodeToString(p[:n]),
		})
	}
	return n, err
}

func validateLoopback(raw string) (*net.TCPAddr, error) {
	host, portText, err := net.SplitHostPort(raw)
	if err != nil {
		return nil, fmt.Errorf("address: %w", err)
	}
	if host != "127.0.0.1" {
		return nil, fmt.Errorf("host must be literal 127.0.0.1, got %q", host)
	}
	port, err := strconv.Atoi(portText)
	if err != nil || port < 1 || port > 65535 {
		return nil, fmt.Errorf("port must be 1..65535, got %q", portText)
	}
	return &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1), Port: port}, nil
}

func (o options) validate() error {
	if _, err := validateLoopback(o.listen); err != nil {
		return fmt.Errorf("listen: %w", err)
	}
	if _, err := validateLoopback(o.advertiseGame); err != nil {
		return fmt.Errorf("advertise-game: %w", err)
	}
	if strings.TrimSpace(o.config) == "" {
		return errors.New("config path is required")
	}
	if strings.TrimSpace(o.out) == "" {
		return errors.New("out directory is required")
	}
	if o.seconds < 1 || o.seconds > maxSeconds {
		return fmt.Errorf("seconds must be 1..%d, got %d", maxSeconds, o.seconds)
	}
	if o.maxConn < 1 || o.maxConn > maxConnections {
		return fmt.Errorf("max-connections must be 1..%d, got %d", maxConnections, o.maxConn)
	}
	if o.lingerSeconds < 0 || o.lingerSeconds > 60 {
		return fmt.Errorf("linger-seconds must be 0..60, got %d", o.lingerSeconds)
	}
	return nil
}

func parseOptions(args []string, stderr io.Writer) (options, error) {
	var o options
	fs := flag.NewFlagSet("channelgate", flag.ContinueOnError)
	fs.SetOutput(stderr)
	fs.StringVar(&o.config, "config", defaultConfig, "channel Config JSON")
	fs.StringVar(&o.listen, "listen", defaultListen, "literal 127.0.0.1:port channel listener")
	fs.StringVar(&o.advertiseGame, "advertise-game", defaultGame, "literal 127.0.0.1:port advertised to the client")
	fs.StringVar(&o.out, "out", "", "fresh evidence directory (required)")
	fs.IntVar(&o.seconds, "seconds", defaultSeconds, "bounded lifetime in seconds (1..900)")
	fs.IntVar(&o.maxConn, "max-connections", defaultMaxConn, "stop accepting after this many connections (1..256)")
	fs.IntVar(&o.lingerSeconds, "linger-seconds", 0, "keep each successfully answered channel connection open this many seconds (0..60)")
	fs.StringVar(&o.legacyFixtures, "legacy-fixtures", "", "optional old-server plaintext fixture directory (script.bin + directory.bin)")
	fs.BoolVar(&o.legacyPreservePorts, "legacy-preserve-ports", false, "with -legacy-fixtures, rewrite only hosts and keep every original channel port")
	if err := fs.Parse(args); err != nil {
		return o, err
	}
	if fs.NArg() != 0 {
		return o, fmt.Errorf("unexpected arguments: %v", fs.Args())
	}
	return o, o.validate()
}

func writeNewFile(path string, data []byte) error {
	f, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		return err
	}
	_, writeErr := f.Write(data)
	closeErr := f.Close()
	if writeErr != nil {
		return writeErr
	}
	return closeErr
}

func run(o options, stdout io.Writer) error {
	if err := o.validate(); err != nil {
		return err
	}
	listenAddr, err := validateLoopback(o.listen)
	if err != nil {
		return err
	}
	cfg, err := channel.Load(o.config)
	if err != nil {
		return fmt.Errorf("load channel config: %w", err)
	}
	var legacy *channel.LegacyFixture
	if o.legacyFixtures != "" {
		fixture, loadErr := channel.LoadLegacyFixtures(o.legacyFixtures)
		if loadErr != nil {
			return fmt.Errorf("load legacy fixtures: %w", loadErr)
		}
		legacy = &fixture
		legacy.PreservePorts = o.legacyPreservePorts
	}
	out, err := filepath.Abs(o.out)
	if err != nil {
		return fmt.Errorf("resolve out: %w", err)
	}
	if err := os.MkdirAll(out, 0755); err != nil {
		return fmt.Errorf("create out: %w", err)
	}
	runPath := filepath.Join(out, "run.json")
	eventsPath := filepath.Join(out, "events.jsonl")
	for _, path := range []string{runPath, eventsPath} {
		if _, err := os.Stat(path); err == nil {
			return fmt.Errorf("evidence file already exists: %s", path)
		} else if !errors.Is(err, os.ErrNotExist) {
			return fmt.Errorf("inspect evidence path: %w", err)
		}
	}

	listener, err := net.ListenTCP("tcp4", listenAddr)
	if err != nil {
		return fmt.Errorf("listen tcp4 %s: %w", listenAddr, err)
	}
	defer listener.Close()
	events, err := os.OpenFile(eventsPath, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		return fmt.Errorf("create events file: %w", err)
	}
	defer events.Close()
	rec := &recorder{out: io.MultiWriter(events, stdout)}
	started := time.Now()
	meta := map[string]any{
		"started_utc": started.UTC().Format(time.RFC3339Nano), "pid": os.Getpid(),
		"mode": "channel_protocol_loopback_only", "config": o.config,
		"listen": listener.Addr().String(), "advertised_game": o.advertiseGame,
		"seconds": o.seconds, "max_connections": o.maxConn,
		"linger_seconds": o.lingerSeconds,
		"channel_id":     cfg.ChannelID, "server_id": cfg.ServerID, "channel_name": cfg.Name,
		"out":                   out,
		"legacy_fixtures":       o.legacyFixtures,
		"legacy_preserve_ports": o.legacyPreservePorts,
	}
	raw, err := json.MarshalIndent(meta, "", "  ")
	if err != nil {
		return err
	}
	if err := writeNewFile(runPath, append(raw, '\n')); err != nil {
		return fmt.Errorf("write run metadata: %w", err)
	}
	rec.emit(map[string]any{"event": "listening", "listen": listener.Addr().String(), "advertised_game": o.advertiseGame})
	deadline := started.Add(time.Duration(o.seconds) * time.Second)
	if err := listener.SetDeadline(deadline); err != nil {
		return fmt.Errorf("set accept deadline: %w", err)
	}

	var wg sync.WaitGroup
	accepted := 0
	reason := ""
	var acceptErr error
	for accepted < o.maxConn {
		conn, err := listener.AcceptTCP()
		if err != nil {
			var netErr net.Error
			if errors.As(err, &netErr) && netErr.Timeout() {
				reason = "timeout"
			} else {
				reason = "accept_error"
				acceptErr = err
				rec.emit(map[string]any{"event": "accept_error", "error": err.Error()})
			}
			break
		}
		accepted++
		id := accepted
		rec.emit(map[string]any{"event": "channel_accepted", "connection": id, "remote": conn.RemoteAddr().String()})
		wg.Add(1)
		go func() {
			defer wg.Done()
			// channel.Handle defers Close. Suppress that close when lingering so
			// the frame exchange can be followed by a live channel connection.
			holdClose := o.lingerSeconds > 0
			tap := &tapConn{Conn: conn, id: id, rec: rec, holdClose: holdClose}
			emit := func(event map[string]any) {
				event["connection"] = id
				rec.emit(event)
			}
			var err error
			if legacy != nil {
				// Old transparent server used the local UTC+8 calendar date.
				token := channel.LegacyToken(time.Now().In(time.FixedZone("UTC+8", 8*60*60)))
				err = channel.HandleLegacy(tap, *legacy, o.advertiseGame, token, emit)
			} else {
				err = channel.Handle(tap, cfg, o.advertiseGame, emit)
			}
			if err == nil && holdClose {
				rec.emit(map[string]any{"event": "channel_hold_begin", "connection": id, "seconds": o.lingerSeconds})
				time.Sleep(time.Duration(o.lingerSeconds) * time.Second)
				rec.emit(map[string]any{"event": "channel_hold_end", "connection": id})
			}
			_ = conn.Close()
			finished := map[string]any{"event": "channel_finished", "connection": id, "success": err == nil}
			if err != nil {
				finished["error"] = err.Error()
			}
			rec.emit(finished)
		}()
	}
	if accepted >= o.maxConn && reason == "" {
		reason = "max_connections"
	}
	_ = listener.Close()
	wg.Wait()
	rec.emit(map[string]any{
		"event": "stopped", "reason": reason, "accepted": accepted,
		"elapsed_seconds": time.Since(started).Seconds(),
	})
	if acceptErr != nil {
		return fmt.Errorf("accept: %w", acceptErr)
	}
	return nil
}

func main() {
	o, err := parseOptions(os.Args[1:], os.Stderr)
	if err == nil {
		err = run(o, os.Stdout)
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, "channelgate:", err)
		os.Exit(2)
	}
}
