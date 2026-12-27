using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalBattlePassSocialStore
{
    private const string PassSocialDomain="s9a1_pass_social";
    private static LocalBattlePassSocial ReadPassSocial(Db sql,long uid,string season,long day)
    {
        var value=AdventureDoc(sql,uid,PassSocialDomain) is {} text
            ?JsonSerializer.Deserialize<LocalBattlePassSocial>(text)??throw new InvalidDataException("Invalid Battle Pass social data")
            :new LocalBattlePassSocial();
        return value.Current(season,day);
    }
    public async ValueTask<LocalBattlePassSocial> ReadBattlePassSocialAsync(LocalAccountSnapshot account,string season,long day,CancellationToken token)
    {
        if(_playersRoot==null)return new(season,day);
        try
        {
            using var db=await OpenLocal(token,writer:false,readOnly:true);
            using var tx=db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx,local:true);
            return ReadPassSocial(sql,AdventureUid(sql,account.Account),season,day);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BattlePassSocialRead",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassSocialAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassSocialPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,account.Selected!,plan.Apply(before),null,token,passSocial:plan);

    private void SavePassSocial(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalBattlePassSocialPlan plan)
    {
        if(_playersRoot==null||!LocalItemRules.SameAssets(next,plan.Apply(before)))
            throw new InvalidDataException("Invalid Battle Pass social award");
        var sql=new Db(db,tx,local:true);
        long uid=AdventureUid(sql,account.Account),now=plan.Now.ToUnixTimeSeconds();
        var prior=plan.Before;
        if(ReadPassSocial(sql,uid,prior.Season,prior.Day)!=prior)
            throw new InvalidDataException("Battle Pass social data changed");
        if(plan.Mode==0)
        {
            int delivered=0;
            foreach(long peer in FriendBook(sql,uid,now).Contacts.Where(c=>c.State==LocalAccountFriendState.Friend)
                .Select(c=>c.Id).Distinct())
            {
                if(peer==uid||sql.Value("SELECT local_key FROM s9a1_accounts WHERE native_id=@p0",peer) is not string key
                    ||SocialBlockedPair(db,tx,account.Account,key)
                    ||!FriendBook(sql,peer,now).Contacts.Any(c=>c.Id==uid&&c.State==LocalAccountFriendState.Friend))continue;
                var theirs=ReadPassSocial(sql,peer,prior.Season,prior.Day);
                WriteAdventureDoc(sql,peer,PassSocialDomain,JsonSerializer.Serialize(theirs with {Received=checked(theirs.Received+1)}));
                delivered++;
            }
            if(delivered==0)throw new InvalidDataException("No eligible adventure friends");
        }
        WriteAdventureDoc(sql,uid,PassSocialDomain,JsonSerializer.Serialize(prior.Action(plan.Mode,plan.Tier).Next));
    }
}
