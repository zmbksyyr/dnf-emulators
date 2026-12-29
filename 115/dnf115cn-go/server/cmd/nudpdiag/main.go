// Command nudpdiag is an isolated, passive UDP receiver for the local
// 56.5.15.0 bring-up. It never replies to datagrams and never uses the
// legacy channelprobe server path.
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
	"time"
)

const (
	defaultListen       = "127.0.0.1:39400"
	defaultSeconds      = 120
	maxSeconds          = 900
	defaultMaxDatagrams = 64
	maxDatagrams        = 1024
	maxUDPPayload       = 65535
)

type options struct {
	listen       string
	out          string
	seconds      int
	maxDatagrams int
}

type runRecord struct {
	StartedUTC   string `json:"started_utc"`
	PID          int    `json:"pid"`
	Mode         string `json:"mode"`
	Listen       string `json:"listen"`
	Seconds      int    `json:"seconds"`
	MaxDatagrams int    `json:"max_datagrams"`
	Out          string `json:"out"`
}

type eventRecord struct {
	Time       string `json:"time"`
	Event      string `json:"event"`
	Remote     string `json:"remote,omitempty"`
	Bytes      int    `json:"bytes,omitempty"`
	Hex        string `json:"hex,omitempty"`
	Reason     string `json:"reason,omitempty"`
	Datagrams  int    `json:"datagrams,omitempty"`
	TotalBytes int    `json:"total_bytes,omitempty"`
	Error      string `json:"error,omitempty"`
}

type captureSummary struct {
	Reason    string
	Datagrams int
	Bytes     int
}

func validateListenAddress(raw string) (*net.UDPAddr, error) {
	host, portText, err := net.SplitHostPort(raw)
	if err != nil {
		return nil, fmt.Errorf("listen address: %w", err)
	}
	if host != "127.0.0.1" {
		return nil, fmt.Errorf("listen host must be literal 127.0.0.1, got %q", host)
	}
	port, err := strconv.Atoi(portText)
	if err != nil || port < 1 || port > 65535 {
		return nil, fmt.Errorf("listen port must be 1..65535, got %q", portText)
	}
	return &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: port}, nil
}

func (o options) validate() error {
	if _, err := validateListenAddress(o.listen); err != nil {
		return err
	}
	if o.seconds < 1 || o.seconds > maxSeconds {
		return fmt.Errorf("seconds must be 1..%d, got %d", maxSeconds, o.seconds)
	}
	if o.maxDatagrams < 1 || o.maxDatagrams > maxDatagrams {
		return fmt.Errorf("max-datagrams must be 1..%d, got %d", maxDatagrams, o.maxDatagrams)
	}
	if strings.TrimSpace(o.out) == "" {
		return errors.New("out directory is required")
	}
	return nil
}

func parseOptions(args []string, stderr io.Writer) (options, error) {
	var o options
	fs := flag.NewFlagSet("nudpdiag", flag.ContinueOnError)
	fs.SetOutput(stderr)
	fs.StringVar(&o.listen, "listen", defaultListen, "loopback UDP listen address; literal 127.0.0.1:port only")
	fs.StringVar(&o.out, "out", "", "fresh evidence directory (required)")
	fs.IntVar(&o.seconds, "seconds", defaultSeconds, "bounded lifetime in seconds (1..900)")
	fs.IntVar(&o.maxDatagrams, "max-datagrams", defaultMaxDatagrams, "exit after this many datagrams (1..1024)")
	if err := fs.Parse(args); err != nil {
		return o, err
	}
	if fs.NArg() != 0 {
		return o, fmt.Errorf("unexpected arguments: %v", fs.Args())
	}
	return o, o.validate()
}

func capture(conn *net.UDPConn, w io.Writer, timeout time.Duration, limit int) (captureSummary, error) {
	var summary captureSummary
	if timeout <= 0 {
		return summary, errors.New("capture timeout must be positive")
	}
	if limit < 1 {
		return summary, errors.New("capture datagram limit must be positive")
	}
	if err := conn.SetReadDeadline(time.Now().Add(timeout)); err != nil {
		return summary, fmt.Errorf("set read deadline: %w", err)
	}
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	buf := make([]byte, maxUDPPayload)
	for summary.Datagrams < limit {
		n, remote, err := conn.ReadFromUDP(buf)
		if err != nil {
			var netErr net.Error
			if errors.As(err, &netErr) && netErr.Timeout() {
				summary.Reason = "timeout"
				break
			}
			summary.Reason = "read_error"
			_ = enc.Encode(eventRecord{
				Time:      time.Now().UTC().Format(time.RFC3339Nano),
				Event:     "stopped",
				Reason:    summary.Reason,
				Datagrams: summary.Datagrams,
				Error:     err.Error(),
			})
			return summary, fmt.Errorf("read udp: %w", err)
		}
		raw := append([]byte(nil), buf[:n]...)
		event := eventRecord{
			Time:   time.Now().UTC().Format(time.RFC3339Nano),
			Event:  "datagram",
			Remote: remote.String(),
			Bytes:  n,
			Hex:    hex.EncodeToString(raw),
		}
		if err := enc.Encode(event); err != nil {
			return summary, fmt.Errorf("write datagram event: %w", err)
		}
		summary.Datagrams++
		summary.Bytes += n
	}
	if summary.Reason == "" {
		summary.Reason = "max_datagrams"
	}
	stop := eventRecord{
		Time:       time.Now().UTC().Format(time.RFC3339Nano),
		Event:      "stopped",
		Reason:     summary.Reason,
		Datagrams:  summary.Datagrams,
		TotalBytes: summary.Bytes,
	}
	if err := enc.Encode(stop); err != nil {
		return summary, fmt.Errorf("write stop event: %w", err)
	}
	return summary, nil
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
	addr, err := validateListenAddress(o.listen)
	if err != nil {
		return err
	}
	out, err := filepath.Abs(o.out)
	if err != nil {
		return fmt.Errorf("resolve out directory: %w", err)
	}
	if err := os.MkdirAll(out, 0755); err != nil {
		return fmt.Errorf("create out directory: %w", err)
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

	conn, err := net.ListenUDP("udp4", addr)
	if err != nil {
		return fmt.Errorf("listen udp4 %s: %w", addr, err)
	}
	defer conn.Close()
	events, err := os.OpenFile(eventsPath, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		return fmt.Errorf("create events file: %w", err)
	}
	defer events.Close()

	meta := runRecord{
		StartedUTC:   time.Now().UTC().Format(time.RFC3339Nano),
		PID:          os.Getpid(),
		Mode:         "passive_receive_only",
		Listen:       conn.LocalAddr().String(),
		Seconds:      o.seconds,
		MaxDatagrams: o.maxDatagrams,
		Out:          out,
	}
	raw, err := json.MarshalIndent(meta, "", "  ")
	if err != nil {
		return fmt.Errorf("encode run metadata: %w", err)
	}
	raw = append(raw, '\n')
	if err := writeNewFile(runPath, raw); err != nil {
		return fmt.Errorf("write run metadata: %w", err)
	}

	fmt.Fprintf(stdout, "NUDPDIAG_READY listen=%s out=%s seconds=%d max_datagrams=%d mode=passive_receive_only\n",
		conn.LocalAddr(), out, o.seconds, o.maxDatagrams)
	summary, err := capture(conn, io.MultiWriter(events, stdout), time.Duration(o.seconds)*time.Second, o.maxDatagrams)
	if err != nil {
		return err
	}
	fmt.Fprintf(stdout, "NUDPDIAG_STOP reason=%s datagrams=%d bytes=%d\n", summary.Reason, summary.Datagrams, summary.Bytes)
	return nil
}

func main() {
	o, err := parseOptions(os.Args[1:], os.Stderr)
	if err == nil {
		err = run(o, os.Stdout)
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, "nudpdiag:", err)
		os.Exit(2)
	}
}
