using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal GameSession? MailDeleteOwner(string account,ushort character,long revision)
    {
        GameSession? owner=null;
        foreach(var session in _sessions.Values)
        {
            var snapshot=session.Snapshot;
            if(!snapshot.Active||snapshot.Get<LocalAccountSnapshot>() is not {} current
                ||!LocalEntryRules.Owns(current,session.Id,account))continue;
            if(owner!=null||current.Selected?.Id!=character||current.Selected.Revision!=revision
                ||!LocalGmDeleteMailRules.Ready(snapshot,current))return null;
            owner=session;
        }
        return owner;
    }

    internal async Task<(bool Deleted,bool Pushed)> DeleteWebMailAsync(LocalGmDeleteMailCommand edit,CancellationToken token)
    {
        var owner=MailDeleteOwner(edit.Account,edit.Character,edit.Revision);
        if(owner==null)return default;
        var reply=await owner.SubmitAsync(edit,token);
        if(reply.Outcome is not LocalCommerceOutcome {Result:LocalCommerceStatus.MailChanged,Apply:true} result
            ||result.Account.Selected is not {} character||character.Id!=edit.Character||character.Revision!=edit.Revision+1
            ||character.Gameplay.Mailbox.Mails.Count(m=>edit.MailIds.Contains(m.MailId)&&m.Deleted&&m.FullyClaimed&&!m.Saved)!=edit.MailIds.Length)
            return default;
        log.LogInformation("GmWebMailDeleted {Account} {Character} {MailId} {Revision}",edit.Account,edit.Character,string.Join(',',edit.MailIds),character.Revision);
        bool pushed=await NotifyCommittedAsync(result.Account,
            (ctx,ct)=>LocalCommerceModule.ProjectMailboxAsync(ctx,0,result.Account,ct),token);
        return (true,pushed);
    }
}

public sealed partial class GmWebService
{
    private sealed record MailEntry(long Id,string? Issue,object Row);
    internal sealed record MailCharacterRef(long Id,string Account,string Name,string? Cid);
    internal sealed record MailSenderInfo(bool System,long? CharacterId,string? Cid);

    // 玩家邮件的发件人是角色名，可反查角色 ID 与 CID；系统/活动/拍卖邮件发件人是机构标签。
    internal static MailSenderInfo ResolveMailSender(string sender,string deliveryKey,ILookup<string,MailCharacterRef> charactersByName)
    {
        bool system=!deliveryKey.StartsWith("player:",StringComparison.Ordinal);
        var match=system||string.IsNullOrWhiteSpace(sender)?null:charactersByName[LocalEntryRules.NameKey(sender)].FirstOrDefault();
        return new(system,match?.Id,match?.Cid);
    }

    // 与 ReadCharacters 相同的本地角色 → 原生 CID 映射；玩家邮件的 Sender 是发件角色名，用它反查角色 ID 与 CID。
    private (Dictionary<long,MailCharacterRef> ById,ILookup<string,MailCharacterRef> ByName) ReadMailCharacterRefs()
    {
        using var connection=Open();
        string prefix=LocalTablePrefix(connection);
        var source=AccountSource(connection,prefix);
        string cid=source.HasRoster?"CAST(n.id AS TEXT)":"NULL";
        string roster=source.HasRoster? """
            LEFT JOIN s9a1_roster r ON r.local_id=c.id
            LEFT JOIN character n ON n.id=r.native_id AND n.creation_id=r.creation_id AND n.account_id=a.uid
            """ :"";
        using var command=connection.CreateCommand();
        command.CommandText=$"""
            SELECT c.id,c.account,c.name,{cid}
            FROM {prefix}local_entry_characters c JOIN ({source.Sql}) a ON a.account=c.account
            {roster}
            ORDER BY c.id
            """;
        using var reader=command.ExecuteReader();
        var rows=new List<MailCharacterRef>();
        while(reader.Read())
            rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),reader.IsDBNull(3)?null:reader.GetString(3)));
        return(rows.ToDictionary(item=>item.Id),rows.ToLookup(item=>LocalEntryRules.NameKey(item.Name),StringComparer.Ordinal));
    }

    // A missing flag in legacy JSON cannot be interpreted as permission to delete.
    internal static bool KnownMailState(JsonElement mail)
    {
        static bool Flag(JsonElement row,string key)=>row.TryGetProperty(key,out var value)
            &&value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        return mail.ValueKind==JsonValueKind.Object&&Flag(mail,"Saved")&&Flag(mail,"Deleted")&&Flag(mail,"GoldClaimed")
            &&mail.TryGetProperty("Gold",out var gold)&&gold.ValueKind==JsonValueKind.Number&&gold.TryGetUInt32(out _)
            &&mail.TryGetProperty("Attachments",out var items)&&items.ValueKind==JsonValueKind.Array
            &&items.EnumerateArray().All(a=>a.ValueKind==JsonValueKind.Object&&Flag(a,"Claimed")
                &&a.TryGetProperty("Asset",out var asset)&&asset.ValueKind==JsonValueKind.Object);
    }

    private List<MailEntry> MailEntries(CharacterRow row)
    {
        List<MailEntry> entries=[];
        var (charactersById,charactersByName)=ReadMailCharacterRefs();
        string? recipientCid=charactersById.GetValueOrDefault(row.Id)?.Cid;
        using var document=JsonDocument.Parse(row.Gameplay);
        if(!TryGet(document.RootElement,"Mailbox",out var box)||!TryGet(box,"Mails",out var mails)
            ||mails.ValueKind!=JsonValueKind.Array)return entries;
        LocalMailboxPage? page=null;
        LocalMailboxState? state=null;
        try
        {
            state=box.Deserialize<LocalMailboxState>();
            if(state!=null)page=LocalMailboxRules.Project(state);
        }
        catch(Exception e) when(e is InvalidDataException or JsonException or ArgumentException or NullReferenceException)
        { /* Keep historical rows readable. A malformed aggregate grants no delete permissions. */ }
        bool ready=row.Id is >0 and <=ushort.MaxValue&&
            (operators.MailDeleteOwner(row.Account,(ushort)row.Id,row.Revision)!=null||
             NativeEditing&&!operators.IsCharacterOnline(row.Account,(ushort)row.Id));
        int index=0;
        foreach(var mail in mails.EnumerateArray())
        {
            long id=Number(mail,"MailId"),gold=Number(mail,"Gold"),itemId=0,count=0;
            bool Flag(string name)=>TryGet(mail,name,out var value)&&value.ValueKind==JsonValueKind.True;
            bool claimed=gold==0||Flag("GoldClaimed");
            if(TryGet(mail,"Attachments",out var attachments)&&attachments.ValueKind==JsonValueKind.Array)
                foreach(var a in attachments.EnumerateArray())
                {
                    if(itemId==0&&TryGet(a,"Asset",out var asset))
                    {
                        if(TryGet(asset,"Template",out var template))itemId=Number(template,"TemplateId");
                        count=Number(asset,"Count");
                    }
                    claimed&=TryGet(a,"Claimed",out var flag)&&flag.ValueKind==JsonValueKind.True;
                }
            bool known=page!=null&&KnownMailState(mail)&&state!.Mails[index].MailId==id;
            string? issue=known?LocalGmDeleteMailRules.Refusal(state!.Mails[index],page!):"邮件状态不完整";
            bool selectable=issue==null;
            if(!ready)issue??="请用目标角色回到普通城镇，再刷新邮箱";
            string sender=Text(mail,"Sender")??"";
            var senderInfo=ResolveMailSender(sender,Text(mail,"DeliveryKey")??"",charactersByName);
            entries.Add(new(id,issue,new
            {
                id=id.ToString(CultureInfo.InvariantCulture),revision=row.Revision.ToString(CultureInfo.InvariantCulture),
                createdAt=Number(mail,"Created"),claimed,cancelled=false,itemId,listType=1,count,itemName="",gold,
                sender,senderSystem=senderInfo.System,senderCharacterId=senderInfo.CharacterId,senderCid=senderInfo.Cid,
                recipientName=row.Name,recipientCharacterId=row.Id,recipientCid,
                read=Flag("Read"),deleted=Flag("Deleted"),saved=Flag("Saved"),
                expired=false,expiresAt=(long?)null,growth=(object?)null,known,selectable,deletable=issue==null,refusal=issue
            }));
            index++;
        }
        return entries;
    }

    private object[]? BuildSafeMail(long id)=>ReadCharacter(id) is {} row
        ?MailEntries(row).OrderByDescending(m=>m.Id).Select(m=>m.Row).ToArray():null;

    internal static bool ParseMailDelete(JsonElement body,out ImmutableArray<long> mailIds,out long revision)
    {
        mailIds=[];revision=0;
        static bool Exact(JsonElement raw,out long value)
        {
            value=0;
            return raw.ValueKind==JsonValueKind.String
                &&long.TryParse(raw.GetString(),NumberStyles.None,CultureInfo.InvariantCulture,out value)
                &&value.ToString(CultureInfo.InvariantCulture)==raw.GetString();
        }
        if(body.ValueKind!=JsonValueKind.Object||body.EnumerateObject().Count()!=3
            ||!body.TryGetProperty("mailIds",out var list)||list.ValueKind!=JsonValueKind.Array||list.GetArrayLength() is <1 or >100)return false;
        var ids=ImmutableArray.CreateBuilder<long>();
        foreach(var raw in list.EnumerateArray())
            if(Exact(raw,out long id)&&id>0&&!ids.Contains(id))ids.Add(id);else return false;
        mailIds=ids.ToImmutable();
        return body.TryGetProperty("revision",out var version)&&Exact(version,out revision)
            &&body.TryGetProperty("requestId",out var request)&&request.ValueKind==JsonValueKind.String
            &&request.TryGetGuid(out var guid)&&guid!=Guid.Empty;
    }

    private async Task<IResult> DeleteMail(long id,HttpContext context,CancellationToken token)
    {
        var body=await ReadJsonAsync(context,token);
        if(id is <1 or >ushort.MaxValue||body==null||!ParseMailDelete(body.Value,out var mailIds,out var revision))
            return Error("请选择 1～100 封未收藏的邮件。");
        var row=ReadCharacter(id);
        if(row==null)return NotFound();
        IResult Stale()=>JsonResult(new {error="角色或邮箱已变化，请刷新后核对。",reason="gm_revision_changed"},409);
        if(row.Revision!=revision)return Stale();
        var entries=MailEntries(row);
        foreach(long mailId in mailIds)
        {
            var entry=entries.FirstOrDefault(m=>m.Id==mailId);
            if(entry==null)return Stale();
            if(entry.Issue!=null)return Error(entry.Issue,409);
        }
        if(NativeEditing&&!operators.IsCharacterOnline(row.Account,(ushort)id))
        {
            try
            {
                // Recheck ownership under the account queue / BEGIN IMMEDIATE. Never overwrite a
                // character that entered town or changed after the operator opened confirmation.
                await EditSaveAsync(row.Account,(db,tx)=>
                {
                    var who=Identify(db,tx,id);
                    if(who.Account!=row.Account||who.Revision!=revision)
                        throw new InvalidDataException("角色或邮箱已变化，请刷新后核对。");
                    return who;
                },(db,tx)=>
                {
                    var gameplay=JsonNode.Parse(row.Gameplay)!.AsObject();
                    var before=gameplay["Mailbox"]?.Deserialize<LocalMailboxState>()
                        ??throw new InvalidDataException("未读取到完整邮箱。");
                    var after=LocalMailboxRules.Discard(before,mailIds);
                    LocalMailboxRules.Validate(after);
                    gameplay["Mailbox"]=JsonSerializer.SerializeToNode(after);
                    if(Run(db,tx,"""
                        UPDATE s9a1_local_entry_characters SET gameplay_json=@p0,revision=revision+1
                        WHERE id=@p1 AND account=@p2 AND revision=@p3 AND gameplay_json=@p4
                        """,gameplay.ToJsonString(),id,row.Account,revision,row.Gameplay)!=1)
                        throw new InvalidDataException("角色或邮箱已变化，请刷新后核对。");
                },LiveTopics("delete-mail"),token,snapshot=>
                    snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==id?"角色刚刚上线，请刷新邮箱后重试。":null);
                log.LogInformation("GmWebOfflineMailDeleted {Character} {Count} {Revision}",id,mailIds.Length,revision+1);
                return JsonResult(new {success=true,message=$"已从「{row.Name}」的邮箱删除 {mailIds.Length} 封邮件。"});
            }
            catch(InvalidDataException ex){return JsonResult(new {error=ex.Message,reason="gm_revision_changed"},409);}
        }
        var result=await operators.DeleteWebMailAsync(new(row.Account,(ushort)id,revision,mailIds),token);
        if(!result.Deleted)return Stale();
        return JsonResult(new {success=true,message=$"已删除 {mailIds.Length} 封邮件"+(result.Pushed?"。":"，请重新打开游戏邮箱核对。")});
    }
}
