package main

import (
	"bytes"
	"net/http"
	"net/http/httptest"
	"os"
	"testing"
)

func TestTicketSettingPartialSaveAndClear(t *testing.T) {
	t.Chdir(t.TempDir())
	if err := os.Mkdir("configs", 0700); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(activitySettingsPath, []byte(`{"settings":{"DFO_FATIGUE_FREE":"1","DFO_DUNGEON_TICKET_FREE":"1","custom":"keep"}}`), 0600); err != nil {
		t.Fatal(err)
	}
	s := &server{}
	for _, value := range []string{"0", ""} {
		body := []byte(`{"settings":{"DFO_DUNGEON_TICKET_FREE":"` + value + `"}}`)
		r := httptest.NewRequest(http.MethodPost, "/api/launcher/activities/set", bytes.NewReader(body))
		w := httptest.NewRecorder()
		s.handleActivitiesSet(w, r)
		if w.Code != 200 {
			t.Fatalf("%d %s", w.Code, w.Body.String())
		}
		settings, err := readActivitySettings()
		if err != nil || settings["DFO_FATIGUE_FREE"] != "1" || settings["custom"] != "keep" || settings["DFO_DUNGEON_TICKET_FREE"] != value {
			t.Fatalf("%v %v", settings, err)
		}
	}
}
