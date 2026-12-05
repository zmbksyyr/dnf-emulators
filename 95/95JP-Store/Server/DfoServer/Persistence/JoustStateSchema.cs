namespace DfoServer.Persistence;

internal static class JoustStateSchema
{
    internal const string Sql = """
        CREATE TABLE character_joust(
          character_id INTEGER PRIMARY KEY,
          account TEXT NOT NULL,
          round INTEGER NOT NULL CHECK(round BETWEEN 0 AND 65535),
          knight INTEGER NOT NULL CHECK(knight BETWEEN 0 AND 255),
          amount INTEGER NOT NULL CHECK(amount BETWEEN 0 AND 4294967295),
          source_item_id INTEGER NOT NULL,
          pending INTEGER NOT NULL CHECK(pending IN (0,1)),
          last_bet_unix INTEGER NOT NULL,
          winner INTEGER NOT NULL CHECK(winner BETWEEN 0 AND 255),
          payout INTEGER NOT NULL CHECK(payout BETWEEN 0 AND 4294967295),
          settled_unix INTEGER NOT NULL,
          knight_amounts TEXT NOT NULL DEFAULT '{}',
          FOREIGN KEY(character_id,account) REFERENCES characters(id,account)
        ) STRICT;
        """;
}
