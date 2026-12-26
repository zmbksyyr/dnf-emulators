package catalog

import "testing"

func TestCurrentPVFQuestEligibilityFieldsAreReprojected(t *testing.T) {
	quests, err := LoadQuests("../../../data/catalog/quests.json")
	if err != nil {
		t.Fatal(err)
	}
	creature := quests.Quests[2109]
	if creature.Grade != "[common unique]" || !creature.HasCreatureRequirement || creature.JobChangeQuest != 10 {
		t.Fatalf("creature quest gates were lost: %+v", creature)
	}
	guide := quests.Quests[21650]
	if guide.Grade != "[guide]" || guide.ExposedByNPC != 1 || guide.HasCreatureRequirement || guide.IsEvent {
		t.Fatalf("guide quest visibility was not read from PVF: %+v", guide)
	}
	main := quests.Quests[3154]
	if len(main.PrerequisiteGroups) != 1 || len(main.PrerequisiteGroups[0]) != 1 || main.PrerequisiteGroups[0][0] != 3151 {
		t.Fatalf("main quest prerequisite groups were flattened incorrectly: %+v", main.PrerequisiteGroups)
	}
}
