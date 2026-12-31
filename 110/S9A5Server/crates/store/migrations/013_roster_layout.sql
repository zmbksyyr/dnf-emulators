ALTER TABLE characters ADD COLUMN roster_order INTEGER CHECK(roster_order BETWEEN 0 AND 99);
ALTER TABLE characters ADD COLUMN roster_showcase INTEGER NOT NULL DEFAULT 0 CHECK(roster_showcase BETWEEN 0 AND 255);
CREATE UNIQUE INDEX character_roster_order ON characters(account,roster_order) WHERE roster_order IS NOT NULL;
CREATE UNIQUE INDEX character_roster_showcase ON characters(account,roster_showcase) WHERE roster_showcase != 0;

PRAGMA user_version = 13;
