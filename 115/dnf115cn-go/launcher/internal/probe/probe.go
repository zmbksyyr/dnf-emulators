package probe

import (
	"fmt"
	"net"
	"strconv"
	"time"
)

type Target struct {
	Name string
	Host string
	Port int
}

type Result struct {
	Name       string `json:"name"`
	Address    string `json:"address"`
	OK         bool   `json:"ok"`
	Error      string `json:"error,omitempty"`
	DurationMs int64  `json:"duration_ms"`
}

func (t Target) Address() string {
	return net.JoinHostPort(t.Host, strconv.Itoa(t.Port))
}

// Probe opens one TCP connection to the target within timeout. It closes the
// connection immediately on success and does not send any application bytes.
func Probe(target Target, timeout time.Duration) Result {
	start := time.Now()
	address := target.Address()
	res := Result{Name: target.Name, Address: address}
	conn, err := net.DialTimeout("tcp", address, timeout)
	res.DurationMs = time.Since(start).Milliseconds()
	if err != nil {
		res.Error = err.Error()
		return res
	}
	_ = conn.Close()
	res.OK = true
	return res
}

func ProbeAll(targets []Target, timeout time.Duration) []Result {
	results := make([]Result, 0, len(targets))
	for _, target := range targets {
		results = append(results, Probe(target, timeout))
	}
	return results
}

func AllOK(results []Result) (bool, string) {
	for _, r := range results {
		if !r.OK {
			return false, fmt.Sprintf("%s (%s) 未监听: %s", r.Name, r.Address, r.Error)
		}
	}
	return true, ""
}
