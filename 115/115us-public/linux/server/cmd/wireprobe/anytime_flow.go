package main

import (
	"context"
	"dfolan/internal/activity"
	"dfolan/internal/workflow"
	"encoding/binary"
	"errors"
	"fmt"
	"time"
)

// Verified native NOTI1198: u32 event, u8 extended=0, eight u32 cells.
// 143EEDE50 -> 143FBA760: clears, cumulative[4], days, claimable, animation day.
func anytimeBody(r activity.RoutineRules, p activity.RoutineProgress) []byte {
	values := [8]uint32{}
	next := uint32(0)
	for _, row := range r.Daily {
		if p.Claimed[fmt.Sprintf("day:%d", row.Index)] {
			values[5]++
			continue
		}
		if next == 0 {
			next = row.Index
			values[0] = p.Clears[row.Index]
			values[7] = row.Index - 1
			if r.DailyEligible(p, row.Index) {
				values[6] = 1
			}
		}
	}
	if next == 0 && len(r.Daily) > 0 {
		values[7] = uint32(len(r.Daily) - 1)
		values[0] = r.ProperDungeonCount
	}
	for i, row := range r.Cumulative {
		if i >= 4 {
			break
		}
		if values[5] >= row.Required {
			values[1+i] = 1
		}
		if p.Claimed[fmt.Sprintf("cumulative:%d", row.Index)] {
			values[1+i] = 2
		}
	}
	out := make([]byte, 37)
	binary.LittleEndian.PutUint32(out, 2370)
	for i, v := range values {
		binary.LittleEndian.PutUint32(out[5+i*4:], v)
	}
	return out
}

func (w *worldSession) anytimeStatus(ctx context.Context, now time.Time, kind string, index uint32) (activity.RoutineProgress, error) {
	if w == nil || w.anytime == nil || w.role.ID <= 0 || w.role.AccountID != w.account {
		return activity.RoutineProgress{}, fmt.Errorf("anytime requires owned role")
	}
	now = now.UTC()
	day := now.Add(-9 * time.Hour).Format("2006-01-02")
	result, e := w.anytime.Run(ctx, w.role, workflow.RoutineAction{From: now, Now: now, GameDay: day, ResetHour: 9, ClaimKind: kind, ClaimIndex: index, ObservationKey: fmt.Sprintf("native-anytime:%d:%d:%s:%d", w.role.ID, now.UnixNano(), kind, index)})
	if e == nil && result.CreatedMail && w.notifyBoostMail != nil {
		w.notifyBoostMail(w.role.ID)
	}
	return result.Progress, e
}
func (client *gameConnection) sendAnytimeStatus(now time.Time) error {
	w := client.worldState
	if w == nil || w.anytime == nil || w.role.ID <= 0 {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	p, e := w.anytimeStatus(ctx, now, "", 0)
	if errors.Is(e, activity.ErrRoutineInactive) {
		return nil
	}
	if e != nil {
		if client.event != nil {
			client.event(map[string]any{"kind": "anytime_status_error", "reason": e.Error()})
		}
		return nil
	}
	return client.output.send(0, 1198, anytimeBody(w.anytime.Rules, p))
}

func (client *gameConnection) dispatchAnytime(request *clientRequest) dispatchAction {
	if request.frame.Type != 1 || !request.verified || !client.bootstrapped || client.worldState == nil || client.worldState.anytime == nil || client.selectedCharacterID == 0 {
		return dispatchNext
	}
	daily := request.frame.ID == 681 && len(request.plaintext) == 4 && binary.LittleEndian.Uint32(request.plaintext) == 2370
	cumulative := request.frame.ID == 1288
	if !daily && !cumulative {
		return dispatchNext
	}
	w := client.worldState
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	now := time.Now()
	p, e := w.anytimeStatus(ctx, now, "", 0)
	if e == nil && daily {
		for _, row := range w.anytime.Rules.Daily {
			if !p.Claimed[fmt.Sprintf("day:%d", row.Index)] && w.anytime.Rules.DailyEligible(p, row.Index) {
				p, e = w.anytimeStatus(ctx, now, "day", row.Index)
				break
			}
		}
	}
	if e == nil && cumulative {
		// 143FBA4C0 writes only the last u32 of its 17-byte command structure.
		// The first 13 bytes have no initialized semantic fields in this client.
		if len(request.plaintext) != 17 {
			e = fmt.Errorf("invalid native anytime cumulative length")
		} else {
			idx := binary.LittleEndian.Uint32(request.plaintext[13:])
			if idx >= uint32(len(w.anytime.Rules.Cumulative)) {
				e = fmt.Errorf("anytime cumulative index out of source bounds")
			} else {
				p, e = w.anytimeStatus(ctx, now, "cumulative", w.anytime.Rules.Cumulative[idx].Index)
			}
		}
	}
	if e != nil {
		if client.event != nil {
			client.event(map[string]any{"kind": "anytime_request_refused", "reason": e.Error()})
		}
		return dispatchHandled
	}
	if client.output.send(0, 1198, anytimeBody(w.anytime.Rules, p)) != nil {
		return dispatchClose
	}
	return dispatchHandled
}
