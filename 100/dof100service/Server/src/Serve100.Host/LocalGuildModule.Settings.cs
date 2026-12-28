using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using P = Serve100.Protocol.LocalGuildPackets;

namespace Serve100.Host;

/// <summary>
/// 网页 GM 公会管理的两个开关：自动入会（所有角色自动加入目标公会）和禁止退会。
/// 开关随公会状态保存在 guilds.json；角色创建/删除仍按游戏原本的流程处理。
/// </summary>
public sealed partial class LocalGuildService
{
    internal async Task<object> GmGuildSettingsAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var state=_registry.State;
            var target=state.AutoJoinGuildId>0?_registry.Find(state.AutoJoinGuildId):null;
            return new
            {
                autoJoin=state.AutoJoin,
                blockLeave=state.BlockLeave,
                targetGuildId=target?.Id??0,
                targetGuildName=target?.Name??"",
                guildCount=_registry.Guilds.Count(),
                guilds=_registry.Guilds.OrderBy(g=>g.Id).Select(g=>new {guildId=g.Id,name=g.Name}).ToArray()
            };
        }
        finally{_gate.Release();}
    }

    internal async Task<object> GmSetGuildSwitchesAsync(bool? autoJoin,bool? blockLeave,uint? guildId,CancellationToken token)
    {
        var joined=new List<(ushort Actor,uint GuildId,string Name)>();
        bool created=false,auto,block;
        uint targetId=0;string targetName="";
        await _gate.WaitAsync(token);
        try
        {
            await AdvanceGuildsAsync(token);
            var state=_registry.State;
            if(blockLeave is {} blockValue)state.BlockLeave=blockValue;
            if(autoJoin is {} enable)
            {
                if(enable)
                {
                    var roster=RosterCharacters()??throw new InvalidDataException("无法读取角色列表，请稍后重试。");
                    var target=EnsureAutoJoinGuildLocked(guildId??0,null,roster,out created);
                    // 新建公会时，作为会长的角色也是本次自动入会的一员。
                    if(created&&target.Master is {} master)joined.Add((master.Id,target.Id,master.Name));
                    foreach(var character in roster.OrderBy(c=>c.Id))
                    {
                        if(_registry.Of(character.Id) is not null)continue;
                        if(target.Members.Count>=LocalGuildRules.MemberLimit)break;
                        if(_registry.Join(target.Id,character,Now)==LocalGuildError.None)
                            joined.Add((character.Id,target.Id,character.Name));
                    }
                    state.AutoJoin=true;
                }
                else state.AutoJoin=false;
            }
            auto=state.AutoJoin;block=state.BlockLeave;
            var current=_registry.Find(state.AutoJoinGuildId);
            targetId=current?.Id??0;targetName=current?.Name??"";
            Commit();
        }
        finally{_gate.Release();}
        // 已经保存；在线推送失败不能让保存报错，成员下次打开窗口或重新登录时会同步。
        if(joined.Count>0&&targetId>0)
        {
            Dictionary<ushort,LocalPartyWorld.OnlinePeer> online;
            try{online=await OnlineMapAsync(token);}
            catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or System.Net.Sockets.SocketException)
            {online=[];_log.LogWarning(e,"GmGuildAutoJoinOnlineMapFailed");}
            foreach(var (actor,id,name) in joined)
            {
                if(!online.ContainsKey(actor))continue;
                try{await RefreshAsync(actor,id,token,null,P.Joined(id,targetName,actor,name));}
                catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or System.Net.Sockets.SocketException)
                {_log.LogWarning(e,"GmGuildAutoJoinPushFailed {Actor}",actor);}
            }
            try{await PublishGuildAsync(targetId,0,token);}
            catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or System.Net.Sockets.SocketException)
            {_log.LogWarning(e,"GmGuildAutoJoinPublishFailed {Guild}",targetId);}
        }
        var messages=new List<string>();
        if(autoJoin is {} requested)
        {
            if(requested)
                messages.Add($"已开启自动入会：目标公会「{targetName}」"+(created?"（存档原本没有公会，已自动创建）":"")
                    +(joined.Count>0?$"，本次新加入 {joined.Count} 个角色。":"，本次没有新加入的角色。"));
            else messages.Add("已关闭自动入会。");
        }
        if(blockLeave is {} leave)
            messages.Add(leave?"已开启禁止退会：角色不能主动退出公会，公会也不能解散。":"已关闭禁止退会。");
        return new
        {
            success=true,autoJoin=auto,blockLeave=block,targetGuildId=targetId,targetGuildName=targetName,
            guildCreated=created,joinedCount=joined.Count,guildsChanged=created,message=string.Join(" ",messages)
        };
    }

    /// <summary>角色刚创建好：自动入会开启时直接加入目标公会（没有公会就创建默认公会）。</summary>
    internal async Task CharacterCreatedAsync(LocalGuildCharacter character,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_registry.State.AutoJoin||_registry.Of(character.Id) is not null)return;
            var guild=EnsureAutoJoinGuildLocked(0,character,null,out bool created);
            if(!created)
            {
                if(guild.Members.Count>=LocalGuildRules.MemberLimit)return;
                if(_registry.Join(guild.Id,character,Now)!=LocalGuildError.None)return;
            }
            Commit();
        }
        catch(Exception e) when(e is not OperationCanceledException)
        {
            _log.LogWarning(e,"GuildAutoJoinOnCreateFailed {Actor}",character.Id);
        }
        finally{_gate.Release();}
    }

    /// <summary>角色被删除：按正常退会流程从公会移除，不受禁止退会开关影响；会长被删则顺位转让或解散。</summary>
    internal async Task CharacterDeletedAsync(ushort character,CancellationToken token)
    {
        uint guildId=0;string guildName="";
        ushort? promoted=null;string promotedName="";
        ushort departedId=0;string departedName="";
        bool disbanded=false;ushort[] applicants=[];
        await _gate.WaitAsync(token);
        try
        {
            var error=_registry.RemoveDeleted(character,out var guild,out var removed,out disbanded,out var newMaster);
            if(error!=LocalGuildError.None||guild is null||removed is null)return;
            guildId=guild.Id;guildName=guild.Name;
            departedId=removed.Id;departedName=removed.Name;
            if(newMaster is not null){promoted=newMaster.Id;promotedName=newMaster.Name;}
            if(disbanded)applicants=guild.Applications.Select(a=>a.Id).ToArray();
            Commit();
        }
        catch(Exception e) when(e is not OperationCanceledException)
        {
            _log.LogWarning(e,"GuildDeleteMemberFailed {Actor}",character);
            return;
        }
        finally{_gate.Release();}
        try
        {
            if(disbanded)
            {
                foreach(var applicant in applicants)await PublishPendingAsync(applicant,token);
                return;
            }
            if(promoted is {} master)
                await PublishGuildAsync(guildId,0,token,
                    (P.MasterNoticeOpcode,P.MasterChanged(promotedName)),appointed:master);
            else
                await PublishGuildAsync(guildId,0,token,
                    (P.LeftNoticeOpcode,P.Departed(guildId,guildName,departedId,departedName,1)));
        }
        catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            _log.LogWarning(e,"GuildDeleteMemberNotifyFailed {Actor}",character);
        }
    }

    // 以下方法都在 _gate 内调用。
    private bool TryAutoJoinLocked(LocalGuildCharacter character,out LocalGuild? guild)
    {
        guild=null;
        if(!_registry.State.AutoJoin||_registry.Of(character.Id) is not null)return false;
        guild=EnsureAutoJoinGuildLocked(0,character,null,out bool created);
        if(created)return true;
        if(guild.Members.Count>=LocalGuildRules.MemberLimit)return false;
        return _registry.Join(guild.Id,character,Now)==LocalGuildError.None;
    }

    private LocalGuild EnsureAutoJoinGuildLocked(uint preferredGuildId,LocalGuildCharacter? master,
        IReadOnlyList<LocalGuildCharacter>? roster,out bool created)
    {
        created=false;
        var state=_registry.State;
        var guild=(preferredGuildId>0?_registry.Find(preferredGuildId):null)
            ??_registry.Find(state.AutoJoinGuildId)
            ??_registry.Guilds.OrderBy(g=>g.Id).FirstOrDefault();
        if(guild is not null)
        {
            if(state.AutoJoinGuildId!=guild.Id)state.AutoJoinGuildId=guild.Id;
            return guild;
        }
        master??=roster?.OrderBy(c=>c.Id).FirstOrDefault()
            ??RosterCharacters()?.OrderBy(c=>c.Id).FirstOrDefault();
        if(master is null)throw new InvalidDataException("存档中没有角色，无法创建自动入会公会。");
        if(_registry.Of(master.Id) is not null)throw new InvalidDataException("无法创建自动入会公会：角色已在其他公会中。");
        string name=DefaultGuildName();
        var (made,error)=_registry.Create(master,name,"",null,Now);
        if(made is null||error!=LocalGuildError.None)throw new InvalidDataException("自动创建公会失败："+error);
        state.AutoJoinGuildId=made.Id;created=true;
        return made;
    }

    private string DefaultGuildName()
    {
        const string Base="阿拉德冒险团";
        if(_registry.NameAvailable(Base))return Base;
        for(int i=2;;i++)
        {
            string name=Base+i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(_registry.NameAvailable(name))return name;
        }
    }

    /// <summary>存档里的全部角色；读取失败返回 null（调用方据此避免误删公会成员）。</summary>
    private IReadOnlyList<LocalGuildCharacter>? RosterCharacters()
    {
        if(RosterProvider is not null)return RosterProvider();
        string? path=DatabasePath;
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;
        try
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=5
            }.ToString());
            db.Open();
            string prefix=GmWebService.LocalTablePrefix(db);
            using var command=db.CreateCommand();
            command.CommandText=$"""
                SELECT c.id,c.name,c.account,c.job,c.level,
                       CASE WHEN json_valid(c.gameplay_json)
                            THEN IFNULL(json_extract(c.gameplay_json,'$.Progression.GrowType'),0)&15 ELSE 0 END
                FROM {prefix}local_entry_characters c ORDER BY c.id
                """;
            using var reader=command.ExecuteReader();
            var rows=new List<LocalGuildCharacter>();
            while(reader.Read())
            {
                long id=reader.GetInt64(0);
                if(id<=0||id>ushort.MaxValue)continue;
                string name=reader.IsDBNull(1)?"":reader.GetString(1);
                if(name.Length==0)continue;
                string account=reader.IsDBNull(2)?"":reader.GetString(2);
                byte job=(byte)Math.Clamp(reader.GetInt32(3),byte.MinValue,byte.MaxValue);
                byte level=(byte)Math.Clamp(reader.GetInt32(4),0,255);
                byte grow=(byte)((reader.IsDBNull(5)?0:reader.GetInt64(5))&15);
                rows.Add(new((ushort)id,name,account,job,grow,level));
            }
            return rows;
        }
        catch(Exception e) when(e is SqliteException or IOException or InvalidOperationException)
        {
            _log.LogWarning(e,"GuildRosterReadFailed");
            return null;
        }
    }
}
