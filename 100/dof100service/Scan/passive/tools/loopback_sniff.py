"""Passive loopback capture of the finished (reference) server, no rebinding.

Unlike cn56_wire_relay.py this does not sit in the path: a Windows raw socket
with SIO_RCVALL on 127.0.0.1 sees every loopback IPv4 packet (same idea as
RawCap). TCP payloads are reassembled per connection and written in the relay
record format, so decode_relay_capture.py reads the game files unchanged:
repeated [u8 dir 0=c2s 1=s2c][u64 ns][u32 len][bytes].

Needs administrator. Stop by creating <out>/STOP or with --seconds. Ports in
--redact-ports (HTTP login carries account/password) record only lengths.
Output is private evidence; never publish it.

UDP: payloads go to udp.bin as [u64 ns][4s src][u16 sport][4s dst][u16 dport][u32 len][bytes]
for packets touching --hosts or --udp-ports. Other loopback UDP is only counted per port
pair in index.jsonl, so an unknown game port shows up without keeping other apps' data.
"""
from __future__ import annotations

import argparse
import itertools
import json
import socket
import struct
import time
from pathlib import Path

HEADER = struct.Struct("<BQI")
SIO_RCVALL = 0x98000001
FIN, SYN, RST, ACK = 0x01, 0x02, 0x04, 0x10


def parse_ports(spec: str) -> set[int]:
    ports: set[int] = set()
    for part in filter(None, spec.split(",")):
        first, _, last = part.partition("-")
        ports.update(range(int(first), int(last or first) + 1))
    return ports


class Half:
    """One direction of a TCP stream: in-order delivery from sequence numbers."""

    def __init__(self):
        self.next: int | None = None
        self.pending: dict[int, bytes] = {}
        self.stalled_since: float | None = None
        self.gap_bytes = 0

    def feed(self, seq: int, data: bytes) -> bytes:
        if self.next is None:
            self.next = seq
        out = bytearray()
        delta = (seq - self.next) & 0xFFFFFFFF
        if delta >= 0x80000000:  # starts before next: retransmit / overlap
            skip = (self.next - seq) & 0xFFFFFFFF
            if skip >= len(data):
                return b""
            data, seq = data[skip:], self.next
        elif delta:
            self.pending[seq] = data
            return b""
        out += data
        self.next = (seq + len(data)) & 0xFFFFFFFF
        while self.next in self.pending:
            chunk = self.pending.pop(self.next)
            out += chunk
            self.next = (self.next + len(chunk)) & 0xFFFFFFFF
        self.stalled_since = time.monotonic() if self.pending else None
        return bytes(out)

    def skip_gap(self) -> tuple[int, bytes]:
        """Give up on missing bytes: jump to the earliest buffered segment."""
        first = min(self.pending, key=lambda q: (q - self.next) & 0xFFFFFFFF)
        missing = (first - self.next) & 0xFFFFFFFF
        self.gap_bytes += missing
        self.next = first
        return missing, self.feed(first, self.pending.pop(first))


class Conn:
    def __init__(self, cid, client, server, out: Path, redact: bool):
        self.cid, self.client, self.server, self.redact = cid, client, server, redact
        self.halves = {0: Half(), 1: Half()}
        self.bytes = {0: 0, 1: 0}
        self.sink = (out / f"conn-{cid:05d}-{server[1]}.bin").open("wb")
        self.closed = False

    def data(self, direction, seq, payload):
        chunk = self.halves[direction].feed(seq, payload)
        if chunk:
            self.bytes[direction] += len(chunk)
            self.sink.write(HEADER.pack(direction, time.time_ns(), len(chunk)) + (b"" if self.redact else chunk))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", required=True)
    parser.add_argument("--hosts", default="127.0.0.2", help="server IPs to record (any port)")
    parser.add_argument("--ports", default="7000,7001,7278", help="server ports to record on any loopback IP")
    parser.add_argument("--redact-ports", default="7000")
    parser.add_argument("--udp-ports", default="2311,2312,5063")
    parser.add_argument("--seconds", type=float, default=0)
    args = parser.parse_args()

    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=False)
    hosts = set(filter(None, args.hosts.split(",")))
    ports, redact = parse_ports(args.ports), parse_ports(args.redact_ports)
    index = (out / "index.jsonl").open("a", encoding="utf-8")
    udp_ports = parse_ports(args.udp_ports)
    udp_sink = (out / "udp.bin").open("wb")
    udp_other: dict[tuple, list[int]] = {}

    def event(**fields):
        fields["utc_ns"] = time.time_ns()
        index.write(json.dumps(fields, ensure_ascii=False) + "\n")
        index.flush()

    def is_server(ip, port):
        return ip in hosts or port in ports

    sock = socket.socket(socket.AF_INET, socket.SOCK_RAW, socket.IPPROTO_IP)
    sock.bind(("127.0.0.1", 0))
    sock.setsockopt(socket.IPPROTO_IP, socket.IP_HDRINCL, 1)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 512 * 1024 * 1024)
    rcvbuf = sock.getsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF)
    sock.ioctl(SIO_RCVALL, socket.RCVALL_ON)
    sock.settimeout(0.5)
    event(kind="ready", hosts=sorted(hosts), ports=sorted(ports), redact=sorted(redact), rcvbuf=rcvbuf)
    last_housekeeping = time.monotonic()

    conns: dict[tuple, Conn] = {}
    ids = itertools.count(1)
    deadline = time.monotonic() + args.seconds if args.seconds else None
    stop = out / "STOP"
    try:
        while not stop.exists() and (deadline is None or time.monotonic() < deadline):
            now = time.monotonic()
            if now - last_housekeeping >= 0.5:
                last_housekeeping = now
                for conn in conns.values():
                    if conn.closed:
                        continue
                    conn.sink.flush()
                    for direction, half in conn.halves.items():
                        # A loopback segment that has not arrived after 2s is lost.
                        while half.pending and half.stalled_since and now - half.stalled_since > 2:
                            missing, chunk = half.skip_gap()
                            event(conn=conn.cid, kind="gap", dir=direction, missing=missing,
                                  at=conn.bytes[direction])
                            if chunk:
                                conn.bytes[direction] += len(chunk)
                                conn.sink.write(HEADER.pack(direction, time.time_ns(), len(chunk))
                                                + (b"" if conn.redact else chunk))
            try:
                pkt = sock.recv(65535)
            except socket.timeout:
                continue
            if len(pkt) >= 28 and pkt[9] == 17:
                ihl = (pkt[0] & 0x0F) * 4
                total = struct.unpack_from("!H", pkt, 2)[0] or len(pkt)
                sport, dport = struct.unpack_from("!HH", pkt, ihl)
                body = pkt[ihl + 8:total]
                src, dst = socket.inet_ntoa(pkt[12:16]), socket.inet_ntoa(pkt[16:20])
                if src in hosts or dst in hosts or sport in udp_ports or dport in udp_ports:
                    udp_sink.write(struct.pack("<Q4sH4sHI", time.time_ns(), pkt[12:16], sport, pkt[16:20], dport, len(body)) + body)
                    udp_sink.flush()
                else:
                    tally = udp_other.setdefault((src, sport, dst, dport), [0, 0])
                    tally[0] += 1
                    tally[1] += len(body)
                continue
            if len(pkt) < 20 or pkt[9] != 6:
                continue
            ihl = (pkt[0] & 0x0F) * 4
            total = struct.unpack_from("!H", pkt, 2)[0] or len(pkt)
            src, dst = socket.inet_ntoa(pkt[12:16]), socket.inet_ntoa(pkt[16:20])
            tcp = pkt[ihl:total]
            if len(tcp) < 20:
                continue
            sport, dport, seq = struct.unpack_from("!HHI", tcp, 0)
            flags = tcp[13]
            payload = tcp[(tcp[12] >> 4) * 4:]
            a, b = (src, sport), (dst, dport)
            if flags & SYN and not flags & ACK:
                client, server = a, b  # SYN sender is the client
            elif is_server(*b) and not is_server(*a):
                client, server = a, b
            elif is_server(*a):
                client, server = b, a
            else:
                continue
            if not is_server(*server):
                continue
            key = (client, server)
            conn = conns.get(key)
            if conn is None or conn.closed:
                if conn is not None and not flags & SYN:
                    continue  # trailing packets after close
                conn = Conn(next(ids), client, server, out, server[1] in redact)
                conns[key] = conn
                event(conn=conn.cid, kind="open", client=list(client), server=list(server),
                      saw_syn=bool(flags & SYN))
            direction = 0 if a == client else 1
            if flags & SYN:
                conn.halves[direction].next = (seq + 1) & 0xFFFFFFFF
            elif payload:
                conn.data(direction, seq, payload)
            if flags & (FIN | RST) and not conn.closed:
                conn.fin = getattr(conn, "fin", set()) | {direction}
                if flags & RST or len(conn.fin) == 2:
                    conn.closed = True
                    conn.sink.close()
                    event(conn=conn.cid, kind="close", c2s=conn.bytes[0], s2c=conn.bytes[1],
                          rst=bool(flags & RST), redacted=conn.redact,
                          gaps=conn.halves[0].gap_bytes + conn.halves[1].gap_bytes,
                          stuck=sum(len(h.pending) for h in conn.halves.values()))
    finally:
        sock.ioctl(SIO_RCVALL, socket.RCVALL_OFF)
        for conn in conns.values():
            if not conn.closed:
                conn.sink.close()
                event(conn=conn.cid, kind="open_at_stop", c2s=conn.bytes[0], s2c=conn.bytes[1],
                      gaps=conn.halves[0].gap_bytes + conn.halves[1].gap_bytes,
                      stuck=sum(len(h.pending) for h in conn.halves.values()))
        udp_sink.close()
        for (src, sport, dst, dport), (count, size) in udp_other.items():
            event(kind="udp_other", src=src, sport=sport, dst=dst, dport=dport, packets=count, bytes=size)
        event(kind="stopped")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
