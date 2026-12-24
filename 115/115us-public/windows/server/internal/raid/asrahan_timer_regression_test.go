package raid

import (
	"dfolan/internal/catalog"
	"reflect"
	"testing"
	"time"
)

func TestAsrahanDelayedTickMatchesIncrementalTicks(t *testing.T) {
	r := asrahanKernelFixture()
	r.Normal.Events[0].Behavior = append(r.Normal.Events[0].Behavior, asrahanTokens("[SET]", "[ONE]", 1, "[SET TIMER]", 1, 11, 1)...)
	r.Normal.Events = append(r.Normal.Events, catalog.AsrahanSourceEvent{
		Trigger:  asrahanTokens("[CHECK TIMER END]", 1, 11),
		Behavior: asrahanTokens("[SET]", "[COUNT]", "[+]", "[ONE]", "[SET TIMER]", 1, 11, 1),
	})
	delayed, now := newAsrahanKernel(t, r, nil)
	regular, _ := newAsrahanKernel(t, r, nil)
	for _, s := range []*AsrahanScript{delayed, regular} {
		if err := s.Start("run", now); err != nil {
			t.Fatal(err)
		}
	}
	for i := 1; i <= 5; i++ {
		if err := regular.Tick("run", now.Add(time.Duration(i)*time.Second)); err != nil {
			t.Fatal(err)
		}
	}
	if err := delayed.Tick("run", now.Add(5*time.Second)); err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(delayed.View(), regular.View()) {
		t.Fatalf("delayed tick lost elapsed events: delayed=%d regular=%d", delayed.View().Symbols["[COUNT]"], regular.View().Symbols["[COUNT]"])
	}
}

func TestAsrahanZeroDelayRearmRollsBack(t *testing.T) {
	r := asrahanKernelFixture()
	r.Normal.Events[0].Behavior = append(r.Normal.Events[0].Behavior, asrahanTokens("[SET TIMER]", 1, 11, 1)...)
	r.Normal.Events = append(r.Normal.Events, catalog.AsrahanSourceEvent{
		Trigger: asrahanTokens("[CHECK TIMER END]", 1, 11), Behavior: asrahanTokens("[SET TIMER]", 1, 11, 0),
	})
	s, now := newAsrahanKernel(t, r, nil)
	if err := s.Start("run", now); err != nil {
		t.Fatal(err)
	}
	before := s.View()
	if err := s.Tick("run", now.Add(time.Second)); err == nil {
		t.Fatal("unbounded zero-delay cycle accepted")
	}
	if !reflect.DeepEqual(before, s.View()) {
		t.Fatal("failed timer cascade partially committed")
	}
}
