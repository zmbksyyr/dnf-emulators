package modkit

import (
	"bytes"
	"compress/zlib"
	"crypto/sha256"
	"encoding/binary"
	"fmt"
	"io"
	"os"
)

// pvfPadForNative adds one valid unreferenced group. Native DFO decrypts every
// key's prefix unconditionally, even when the logical archive ends earlier.
// Original metadata, index, pools and compressed payload bytes remain exact.
func pvfPadForNative(src, dst string, minimum, maximum int64) (retErr error) {
	v, closeView, err := openPVFView(src)
	if err != nil {
		return err
	}
	defer closeView()
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	st, err := in.Stat()
	if err != nil {
		return err
	}
	target := minimum + (maximum-minimum)/2
	plainSize := target - st.Size() - 8
	if minimum <= st.Size() || plainSize <= 0 || plainSize > 1<<31-1 {
		return fmt.Errorf("invalid native padding range")
	}
	var packed bytes.Buffer
	zw, err := zlib.NewWriterLevel(&packed, zlib.NoCompression)
	if err != nil {
		return err
	}
	if _, err = io.CopyN(zw, pvfZeros{}, plainSize); err != nil {
		return err
	}
	if err = zw.Close(); err != nil {
		return err
	}
	data := packed.Bytes()
	newSize := st.Size() + 8 + int64(len(data))
	if newSize < minimum || newSize > maximum || int64(v.bodySize)+int64(len(data)) > 1<<31-1 {
		return fmt.Errorf("padding exceeds native key range: %d", newSize)
	}
	pvfDecryptProtected("mAIn", data)
	header := v.header
	binary.LittleEndian.PutUint32(header[32:], uint32(v.bodySize+len(data)))
	binary.LittleEndian.PutUint32(header[36:], uint32(v.groupCount+1))
	pvfDecryptProtected("iNfO", header[:])
	groups := append(append([]byte(nil), v.groups...), make([]byte, 8)...)
	binary.LittleEndian.PutUint32(groups[len(groups)-8:], uint32(v.bodySize+len(data)))
	binary.LittleEndian.PutUint32(groups[len(groups)-4:], uint32(plainSize))
	pvfDecryptProtected("Gidx", groups)
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_EXCL|os.O_RDWR, 0600)
	if err != nil {
		return err
	}
	defer func() {
		out.Close()
		if retErr != nil {
			os.Remove(dst)
		}
	}()
	if _, err = out.Write(header[:]); err != nil {
		return err
	}
	if _, err = in.Seek(48, io.SeekStart); err != nil {
		return err
	}
	if _, err = io.CopyN(out, in, v.groupOff-48); err != nil {
		return err
	}
	if _, err = out.Write(groups); err != nil {
		return err
	}
	if _, err = in.Seek(v.bodyOff, io.SeekStart); err != nil {
		return err
	}
	if _, err = io.CopyN(out, in, int64(v.bodySize)); err != nil {
		return err
	}
	if _, err = out.Write(data); err != nil {
		return err
	}
	if err = out.Sync(); err != nil {
		return err
	}
	nv, closeNew, err := openPVFView(dst)
	if err != nil {
		return err
	}
	defer closeNew()
	if !bytes.Equal(v.table, nv.table) || !bytes.Equal(v.groups, nv.groups[:len(v.groups)]) {
		return fmt.Errorf("padding altered original records/groups")
	}
	// Whole-section hashes prove preservation of every existing compressed group,
	// file payload, native path index and string pool, without trusting record lookup.
	for _, r := range [][3]int64{{48, 48, v.groupOff - 48}, {v.bodyOff, nv.bodyOff, int64(v.bodySize)}} {
		a, b := sha256.New(), sha256.New()
		if _, err = io.Copy(a, io.NewSectionReader(in, r[0], r[2])); err != nil {
			return err
		}
		if _, err = io.Copy(b, io.NewSectionReader(out, r[1], r[2])); err != nil {
			return err
		}
		if !bytes.Equal(a.Sum(nil), b.Sum(nil)) {
			return fmt.Errorf("padding changed original archive section")
		}
	}
	padded, err := pvfCompactReadGroup(out, nv, v.groupCount)
	if err != nil {
		return err
	}
	if int64(len(padded)) != plainSize {
		return fmt.Errorf("padding group size mismatch")
	}
	for _, b := range padded {
		if b != 0 {
			return fmt.Errorf("padding group is not zero-filled")
		}
	}
	return nil
}

type pvfZeros struct{}

func (pvfZeros) Read(p []byte) (int, error) { clear(p); return len(p), nil }
