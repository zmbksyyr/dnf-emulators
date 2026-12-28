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
        LocalSkillsRules.Validate(before.Profile.Skills);
        LocalSkillStyles.Validate(before.Profile);
        LocalSkillBuilds.Validate(before.Profile);
        var next=LocalGmAdvancement.Plan(before.Job,before.Level,before.Profile,branch,stage,
            skills.AdvancementBranches(before.Job),skills,growth,bonusSp,bonusTp);
        var saved=JsonSerializer.Deserialize<LocalCharacterStats>((string)sql.Value(
            "SELECT stats_json FROM s9a1_local_entry_characters WHERE id=@p0",local)!)
            ??throw new InvalidDataException("无法读取角色属性。");
        var stats=before.Level==1?saved:growth.Growth(before.Job,before.Level,next.Progression.GrowType,saved);
        next=next with {Progression=next.Progression with {
            Hp=Math.Min(next.Progression.Hp,checked((uint)stats.Get("hp_max"))),
            Mp=Math.Min(next.Progression.Mp,checked((uint)stats.Get("mp_max")))}};
        WriteCharacter(sql,cid,before with {Profile=next},DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
            [],before,live:true,resetSkillPages:true);
        // The plan already contains the two pages and the local duel build. Apply just
        // these facts to the same character instead of importing every character's
        // inventory, quests and skills from the PVF again during a web transaction.
        sql.Execute("""
            UPDATE s9a1_local_entry_characters SET stats_json=@p1,gameplay_json=json_set(gameplay_json,
                '$.Progression',json(@p2),'$.Skills',json(@p3),'$.SkillStyles',json(@p4),'$.DuelSkills',json(@p5))
            WHERE id=@p0
            """,local,JsonSerializer.Serialize(stats),JsonSerializer.Serialize(next.Progression),
            JsonSerializer.Serialize(next.Skills),JsonSerializer.Serialize(next.SkillStyles),JsonSerializer.Serialize(next.DuelSkills));
        // ApplyPlayerEditAsync requires an empty change log on entry. These two rows
        // were projected above. Leave all other edits for the ordinary refresh.
        sql.Execute("""
            DELETE FROM s9a1_pending WHERE id=@p0 AND domain IN ('native_advancement','native_skills')
              AND list=-1 AND slot=-1
            """,cid);
    }
}
