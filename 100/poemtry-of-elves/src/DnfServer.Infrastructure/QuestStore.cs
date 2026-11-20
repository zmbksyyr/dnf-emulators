// SQLite quest store: one row per (character, quest).
// Table character_quests is created in AccountStore.EnsureSchema
// (the single schema entry point, alongside characters and
// character_appearances).
//   state: 0 = not accepted (no row), 1 = in progress,
//          2 = completed (objectives done, not turned in -- reserved),
//          3 = delivered (FINISH_QUEST, reward granted, terminal).
// A quest with no row counts as NotAccepted. IsQuestCompleted treats
// state >= Completed (2) as done, so the 3149 spawn rule keeps working
// if a future two-step turn-in flow ever splits finish/deliver.

using DnfServer.Game.Quests;
using Microsoft.Data.Sqlite;

namespace DnfServer.Infrastructure;

public sealed class QuestStore
{
    private readonly string _connectionString;

    public QuestStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
    }

    public QuestState GetState(int characterId, int questId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT state FROM character_quests WHERE character_id = @cid AND quest_id = @qid;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@qid", questId);
        object? value = cmd.ExecuteScalar();
        return value == null ? QuestState.NotAccepted : (QuestState)Convert.ToInt32(value);
    }

    public bool IsQuestCompleted(int characterId, int questId)
        => GetState(characterId, questId) >= QuestState.Completed;

    // Accept a quest: only when it is not yet accepted/in progress/
    // completed. Returns false (no row written) when the quest is
    // already in any non-zero state.
    public bool Accept(int characterId, int questId)
    {
        if (GetState(characterId, questId) != QuestState.NotAccepted)
            return false;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO character_quests(character_id, quest_id, state) VALUES(@cid, @qid, 1);";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@qid", questId);
        return cmd.ExecuteNonQuery() == 1;
    }

    // Finish (turn in) a quest: only from InProgress. Talk objectives
    // are satisfied on finish -- there is no NPC dialogue system yet,
    // so the client drives the turn-in after talking to the NPC.
    // Sets Delivered (3) and the completion timestamp.
    public bool Finish(int characterId, int questId)
    {
        if (GetState(characterId, questId) != QuestState.InProgress)
            return false;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE character_quests SET state = 3, completed_at = CURRENT_TIMESTAMP WHERE character_id = @cid AND quest_id = @qid AND state = 1;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@qid", questId);
        return cmd.ExecuteNonQuery() == 1;
    }

    // Give up a quest: only from InProgress. The row is deleted, so
    // the quest returns to NotAccepted and becomes acceptable again.
    public bool GiveUp(int characterId, int questId)
    {
        if (GetState(characterId, questId) != QuestState.InProgress)
            return false;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM character_quests WHERE character_id = @cid AND quest_id = @qid AND state = 1;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@qid", questId);
        return cmd.ExecuteNonQuery() == 1;
    }

    // Quests this character may accept right now: catalog quests with
    // no row (NotAccepted), whose prerequisite (if any) is completed,
    // and whose required level the character meets. Order is catalog
    // order, so the fresh-Lv.1 list is 3105-3112 + 3145 -- matching
    // game-24 send-0071 (after 3145 was accepted, 3105-3112).
    public IReadOnlyList<int> ListAcceptable(int characterId, int level)
    {
        var result = new List<int>();
        foreach (QuestDefinition quest in QuestCatalog.All)
        {
            if (level < quest.RequiredLevel)
                continue;
            if (GetState(characterId, quest.Id) != QuestState.NotAccepted)
                continue;
            if (quest.PrerequisiteQuestId.HasValue
                && !IsQuestCompleted(characterId, quest.PrerequisiteQuestId.Value))
                continue;
            result.Add(quest.Id);
        }
        return result;
    }
}
