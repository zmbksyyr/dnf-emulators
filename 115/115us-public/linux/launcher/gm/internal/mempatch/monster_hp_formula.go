//go:build windows

package mempatch

import (
	"encoding/binary"
	"fmt"
	"math"
	"math/bits"
)

// Mirrors 147220e40 / 147221040; this reads data, never calls game code.
type NativeHPLayerAudit struct {
	Rates       [4]float32 `json:"rates"`
	FinalRate   float32    `json:"finalRate"`
	Addition    int64      `json:"addition"`
	BonusRate   float32    `json:"bonusRate"`
	BeforeFinal int64      `json:"beforeFinal"`
	Effective   int64      `json:"effective"`
}

// Preserve the injury fraction against actual native maxima, not rule factors.
func rescaleEffectiveHP(current uint64, oldMax, newMax int64) (uint64, error) {
	if oldMax <= 0 || newMax <= 0 || current > uint64(oldMax) {
		return 0, fmt.Errorf("当前血量与有效上限不一致，停止写入")
	}
	hi, lo := bits.Mul64(current, uint64(newMax))
	next, _ := bits.Div64(hi, lo, uint64(oldMax))
	if current > 0 && next == 0 {
		next = 1
	}
	return next, nil
}

func decodeNativeFloat(b []byte) (float32, error) {
	stored, guard := binary.LittleEndian.Uint32(b), binary.LittleEndian.Uint32(b[4:])
	bits := (stored ^ 0x1f2a025c) - 4
	expected := stored + bits + 0xc4
	if guard != 0 && expected != 0 && guard != expected {
		return 0, fmt.Errorf("原生浮点属性校验失败")
	}
	f := math.Float32frombits(bits)
	if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) {
		return 0, fmt.Errorf("非法血量系数")
	}
	return f, nil
}

func (h NativeHPLayerAudit) maxima(base uint64) (int64, int64, error) {
	product := float32(1)
	for _, rate := range h.Rates {
		product = float32(product * rate)
	}
	value := (float64(product)*float64(base) + float64(h.Addition)) * (1 + float64(h.BonusRate))
	if math.IsNaN(value) || math.IsInf(value, 0) || value < 0 || value >= float64(math.MaxInt64) {
		return 0, 0, fmt.Errorf("有效血量计算越界")
	}
	before := int64(value)
	if value > 1 && h.FinalRate > 0 {
		value = math.Max(1, value*float64(h.FinalRate))
	}
	if math.IsNaN(value) || math.IsInf(value, 0) || value >= float64(math.MaxInt64) {
		return 0, 0, fmt.Errorf("最终血量计算越界")
	}
	return before, int64(value), nil
}

func (r *MonsterRuntime) hpLayer(id MonsterIdentity, layer int, base uint64) (NativeHPLayerAudit, error) {
	h := NativeHPLayerAudit{}
	b, e := r.read(id.Actor+0x2368+uint64(layer)*0xc38, 0x68)
	if e != nil {
		return h, e
	}
	if DecryptAttr64(binary.LittleEndian.Uint64(b)) != base {
		return h, fmt.Errorf("血量基础值已变化")
	}
	for i := range h.Rates {
		h.Rates[i], e = decodeNativeFloat(b[0x10+i*8:])
		if e != nil {
			return h, e
		}
	}
	h.FinalRate, e = decodeNativeFloat(b[0x30:])
	if e != nil {
		return h, e
	}
	h.BonusRate, e = decodeNativeFloat(b[0x60:])
	if e != nil {
		return h, e
	}
	h.Addition = int64(DecryptAttr64(binary.LittleEndian.Uint64(b[0x48:])))
	h.BeforeFinal, h.Effective, e = h.maxima(base)
	return h, e
}
