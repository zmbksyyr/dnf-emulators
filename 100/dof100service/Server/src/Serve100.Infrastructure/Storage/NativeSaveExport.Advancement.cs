using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Infrastructure.Storage;

public static partial class NativeSaveExport
{
    // Called inside EditOfflinePlayersAsync after checking the owner, creation, revision and receipt.
    public static void ChangeAdvancement(SqliteConnection db,SqliteTransaction tx,long local,long cid,
        long branch,long stage,LocalSkillCatalog skills,ILocalProgressionCatalog growth,int bonusSp,int bonusTp)
    {
        var sql=new Database(db,tx);
        var before=sql.Read($"""
            SELECT {CharacterColumns} FROM s9a1_local_entry_characters
            WHERE id=@p0 AND EXISTS(SELECT 1 FROM s9a1_roster WHERE local_id=@p0 AND native_id=@p1)
            """,ReadCharacter,local,cid).Single();
        var next=LocalGmAdvancement.Plan(before.Job,before.Level,before.Profile,branch,stage,
            skills.AdvancementBranches(before.Job),skills,growth,bonusSp,bonusTp);
        WriteCharacter(sql,cid,before with {Profile=next},DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
            [],before,live:true,resetSkillPages:true);
        // The normal native refresh imports ordinary pages and growth. Duel builds are local-only.
        if(next.DuelSkills!=null)
            sql.Execute("""
                UPDATE s9a1_local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.DuelSkills',json(@p1))
                WHERE id=@p0
                """,local,JsonSerializer.Serialize(next.DuelSkills));
    }
}
