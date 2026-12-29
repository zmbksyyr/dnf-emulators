package channel

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"os"
	"path/filepath"
)

// WithScriptFixture replaces the generated script with its original bytes.
func (c Config) WithScriptFixture(path string) (Config, error) {
	if path == "" {
		return c, fmt.Errorf("script fixture path is empty")
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return c, err
	}
	if len(data) < 64 || len(data)%16 != 0 || !bytes.HasPrefix(data, []byte("[dungeon]")) || data[len(data)-1] != 0 {
		return c, fmt.Errorf("invalid script fixture (%d bytes)", len(data))
	}
	c.script = data
	return c, nil
}

// WithDirectoryFixtures changes only msg18. Zero keeps all groups in file order.
func (c Config) WithDirectoryFixtures(dir string, gid uint64) (Config, error) {
	if dir == "" || gid > 0xffffffff {
		return c, fmt.Errorf("directory fixtures require a folder and a uint32 group id")
	}
	raw, err := os.ReadFile(filepath.Join(dir, "directory.bin"))
	if err != nil {
		return c, err
	}
	data, err := selectDirectory(raw, uint32(gid))
	if err != nil {
		return c, err
	}
	c.directory = data
	return c, nil
}

func selectDirectory(raw []byte, gid uint32) ([]byte, error) {
	if len(raw) < 16 || len(raw)%16 != 0 {
		return nil, fmt.Errorf("bad directory size %d", len(raw))
	}
	le := binary.LittleEndian
	groups := le.Uint32(raw)
	if groups == 0 || groups > 1024 {
		return nil, fmt.Errorf("invalid group count %d", groups)
	}
	// Keep records opaque. DirectoryAt rewrites endpoints in a private copy.
	out := make([]byte, 4)
	var selected uint32
	off := 4
	for i := uint32(0); i < groups; i++ {
		if len(raw)-off < 8 {
			return nil, fmt.Errorf("missing group header %d", i)
		}
		id, count := le.Uint32(raw[off:]), le.Uint32(raw[off+4:])
		off += 8
		if count > 65535 || uint64(count)*64 > uint64(len(raw)-off) {
			return nil, fmt.Errorf("invalid group %d count %d", id, count)
		}
		end := off + int(count)*64
		if gid == 0 || gid == id {
			if gid != 0 && selected != 0 {
				return nil, fmt.Errorf("ambiguous group %d", gid)
			}
			out = le.AppendUint32(out, id)
			out = le.AppendUint32(out, count)
			out = append(out, raw[off:end]...)
			selected++
		}
		off = end
	}
	if !bytes.Equal(raw[off:], []byte{0, 0, 0, 0}) {
		return nil, fmt.Errorf("expected four trailing zero bytes at %d", off)
	}
	if len(out) == 4+int(selected)*8 {
		return nil, fmt.Errorf("no records for group selection %d", gid)
	}
	le.PutUint32(out, selected)
	return append(out, raw[off:]...), nil
}
