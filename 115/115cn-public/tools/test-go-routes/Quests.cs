using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;
using static RouteFixture;

internal static class QuestTests
{
    internal static void Run()
    {
        using var f = new RouteFixture();
        f.Execute("""
            CREATE TABLE metadata(key TEXT, value TEXT);
            INSERT INTO metadata VALUES('complete','true');
            CREATE TABLE content(kind TEXT, id INTEGER, path TEXT, sha256 TEXT, sections TEXT, tokens TEXT);
            INSERT INTO content VALUES
              ('quest',101,'a','','{"[grade]":[["[epic]"]],"[level]":[[10,115]]}','[]'),
              ('quest',102,'b','','{"[grade]":[["[epic]"]],"[level]":[[11,115]]}','[]'),
              ('quest',103,'c','','{"[grade]":[["[epic]"]],"[level]":[[115,115]]}','[]');
            """);
        var store = new SqliteCharacterStore(f.Db);
        var options = new Cn115BootstrapOptions { SupportedTownMaximumLevel = 115, QuestListTrailerHex = new string('0', 10) };
        var chain = new PvfQuestChain(new PvfContentStore(f.Db.DatabasePath));
        var progress = new Cn115Progression(store, options, chain: chain);
        var prepare = new Cn115PastQuestsHandler(true, store, progress, options, NullProtocolLog.Instance);
        var confirm = new Cn115PastQuestsHandler(false, store, progress, options, NullProtocolLog.Instance);
        void Preview(int count)
        {
            f.Send(prepare, 1, new byte[8]).GetAwaiter().GetResult();
            Check(f.Frames.Count == 1 && f.Connection.PastQuestsPending?.Quests.Count == count, "C1422 read-only preview");
        }
        void Confirm() => f.Send(confirm, 2, []).GetAwaiter().GetResult();
        Preview(0);
        f.Execute("UPDATE character SET level=11 WHERE character_id=1");
        Confirm();
        Check(f.Frames.Count >= 3 && store.CompletedQuests(1, 1).Count == 0, "empty preview never skips unlocked story");
        Preview(1);
        f.Execute("UPDATE character SET level=12 WHERE character_id=1");
        Confirm();
        Check(store.CompletedQuests(1, 1).Count == 0, "expanded plan blocked atomically");
        Preview(2);
        f.Connection.PastQuestsPending = f.Connection.PastQuestsPending! with { Until = DateTimeOffset.UtcNow };
        Confirm();
        Check(f.Frames.Count == 0 && store.CompletedQuests(1, 1).Count == 0, "expired confirmation");
        Preview(2);
        f.Select(1);
        Confirm();
        Check(store.CompletedQuests(1, 1).Count == 0, "old selection refused");
        Preview(2);
        Confirm();
        Check(store.CompletedQuests(1, 1).Order().SequenceEqual(new uint[]{101,102}), "confirmed story");
        Confirm();
        Check(f.Frames.Count == 0, "C2279 consumed once");
        f.Execute("UPDATE character SET level=115 WHERE character_id=1; INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES(2,103,X'')");
        Preview(1);
        Confirm();
        Check(store.CompletedQuests(1, 1).Contains(103u), "retains max-level sibling history");
        Console.WriteLine("PASS C1422/C2279");
    }
}
