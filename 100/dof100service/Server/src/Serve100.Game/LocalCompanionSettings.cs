// FreshRoot f1a95c5e · CharStore.Companions / GameServer.CompanionSettings / GameServer.CompanionAdmin
using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalCompanionSettings? Companions {get;init;}
}

// Members holds explicit choices only. Older saves used an empty list for automatic composition.
public sealed record LocalCompanionSettings(bool Enabled,ImmutableArray<int> Members,ImmutableDictionary<int,string> Names)
{
    public static LocalCompanionSettings Empty {get;}=new(false,[],ImmutableDictionary<int,string>.Empty);
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoFill {get;init;}
    [JsonIgnore] public bool IsAutomatic=>AutoFill||Members.IsDefaultOrEmpty;
    public static LocalCompanionSettings For(LocalCharacter c)=>c.Gameplay.Companions??Empty;
    public string DisplayName(int id)=>Names.GetValueOrDefault(id,LocalCompanionRoster.Profile(id).Name);
    public static bool ValidAlias(string name)
    {
        if(string.IsNullOrEmpty(name)||name.Length>12||name[0]=='·'||name[^1]=='·'||name.Contains("··"))return false;
        foreach(char c in name)
            if(c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9'
                or >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff' or '·'))return false;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936).GetByteCount(name)<=12;
    }
}

public enum LocalCompanionAction { Enable,Disable,Set,Auto,Rename,Invite,Dismiss }
public sealed record LocalCompanionSettingsCommand(ushort Character,LocalCompanionAction Action,
    ImmutableArray<int> Members=default,int Id=0,string Name="",int Seats=3):SessionCommand
{
    // Only the world knows all real teammates and which auto-selected actors are on screen.
    public ImmutableArray<int> Following {get;init;}
}

public sealed class LocalCompanionSettingsExecutor(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCompanionSettingsCommand edit)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string text,LocalGameplayStatus status=LocalGameplayStatus.Rejected)=>
            new("LocalCompanionSettings",new LocalGameplayOutcome(status,account,assets,Reason:text));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {Gameplay.Initialized:true} c||c.Id!=edit.Character)
            return Reject("角色已切换，请重新输入。",LocalGameplayStatus.LeaseLost);
        if(account.Phase!=LocalEntryPhase.TownReady||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
            return Reject("请回到城镇或攻坚营地后再调整队友。");
        var saved=LocalCompanionSettings.For(c);
        int capacity=LocalCompanionRoster.Capacity(c.Level);
        LocalCompanionSettings settings;
        try
        {
            switch(edit.Action)
            {
                case LocalCompanionAction.Enable:
                    settings=saved with {Enabled=true,Members=[..saved.Members.Take(capacity)]};break;
                case LocalCompanionAction.Disable:
                    settings=saved with {Enabled=false};break;
                case LocalCompanionAction.Auto:
                    settings=saved with {Enabled=true,Members=[],AutoFill=true};break;
                case LocalCompanionAction.Set:
                    if(edit.Members.IsDefaultOrEmpty||edit.Members.Any(i=>i is <1 or >LocalCompanionRoster.Count))
                        return Reject($"请输入 1 到 {LocalCompanionRoster.Count} 的职业编号。");
                    if(edit.Members.Length>capacity)return Reject($"当前等级最多可带 {capacity} 位队友。");
                    if(edit.Members.Distinct().Count()!=edit.Members.Length)return Reject("同一位队友只能选择一次。");
                    settings=saved with {Enabled=true,Members=edit.Members,AutoFill=false};break;
                case LocalCompanionAction.Invite:
                {
                    if(edit.Id is <1 or >LocalCompanionRoster.Count)return Reject("职业编号超出范围，请输入 ai list 查看。");
                    int limit=Math.Min(capacity,edit.Seats);
                    ImmutableArray<int> assigned=saved.Enabled&&!saved.Members.IsDefault?saved.Members:[];
                    if(assigned.Contains(edit.Id))return Reject("已经邀请过这位队友。");
                    if(assigned.Length>=limit)return Reject("队伍已满，没有可用的队友位置。");
                    bool automatic=saved.Enabled&&saved.IsAutomatic;
                    if(automatic)
                    {
                        var following=edit.Following.IsDefault
                            ?LocalCompanionTeam.Choose([new(c.Id,c.Job,c.Gameplay.Progression.GrowType,c.Level,saved)])
                            :edit.Following;
                        if(following.Take(limit).Contains(edit.Id))return Reject("这位队友已在自动随行。");
                    }
                    settings=saved with {Enabled=true,Members=assigned.Add(edit.Id),AutoFill=automatic};
                    break;
                }
                case LocalCompanionAction.Dismiss:
                {
                    if(edit.Id is <1 or >LocalCompanionRoster.Count)return Reject("职业编号超出范围，请输入 ai list 查看。");
                    if(!saved.Enabled||!saved.Members.Contains(edit.Id))return Reject("只能请离已指定或邀请的队友。");
                    var remaining=saved.Members.Remove(edit.Id);
                    settings=saved with {Members=remaining,Enabled=saved.IsAutomatic||!remaining.IsEmpty};
                    break;
                }
                case LocalCompanionAction.Rename:
                    if(edit.Id is <1 or >LocalCompanionRoster.Count)return Reject("职业编号超出范围，请输入 ai list 查看。");
                    var names=saved.Names.Remove(edit.Id);
                    if(edit.Name.Length!=0)
                    {
                        if(!LocalCompanionSettings.ValidAlias(edit.Name))
                            return Reject("名字限 12 字节，可用中英文、数字和间隔号，最多 6 个常用汉字。");
                        bool Taken(string name)=>string.Equals(edit.Name,name,StringComparison.OrdinalIgnoreCase);
                        if(names.Values.Any(Taken)||account.Characters.Any(p=>Taken(p.Name))
                            ||Enumerable.Range(1,LocalCompanionRoster.Count).Any(i=>Taken(LocalCompanionRoster.Profile(i).Name))
                            ||store is ILocalEntryStore entry&&LocalEntryRules.ValidName(edit.Name)
                                &&!await entry.IsLocalNameAvailableAsync(account,edit.Name,token))
                            return Reject("这个名字已被使用，请换一个。");
                        names=names.Add(edit.Id,edit.Name);
                    }
                    settings=saved with {Names=names};break;
                default:return Reject("输入 ai 查看指令。");
            }
            if(settings.Enabled==saved.Enabled&&settings.AutoFill==saved.AutoFill&&settings.Members.SequenceEqual(saved.Members)
                &&settings.Names.Count==saved.Names.Count&&settings.Names.All(n=>saved.Names.GetValueOrDefault(n.Key)==n.Value))
                return Reject("设定未变化。",LocalGameplayStatus.Unchanged);
            assets=await store.ReadAssetsAsync(account,token);
            var next=c with {Gameplay=c.Gameplay with {Companions=settings}};
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,assets,token);
            try{return new("LocalCompanionSettings",Prepared:new LocalGameplayPrepared(write,account,assets,next,assets,
                (committed,items)=>new(LocalGameplayStatus.Accepted,committed,items,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("角色状态已变化。",LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException){return Reject("设定保存失败。",LocalGameplayStatus.PersistenceFailure);}
        catch(InvalidDataException){return Reject("未能保存队友设定。");}
    }
}
