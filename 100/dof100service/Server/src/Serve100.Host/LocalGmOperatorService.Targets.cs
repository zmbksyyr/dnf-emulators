using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private IEnumerable<(GameSession Session,LocalAccountSnapshot Account)> WebOwners()
    {
        foreach(var session in _sessions.Values)
        {
            var snapshot=session.Snapshot;
            if(snapshot.Active && snapshot.Get<LocalAccountSnapshot>() is {} account
                && LocalEntryRules.Owns(account,session.Id,account.Account))
                yield return (session,account);
        }
    }

    internal GameSession? FindWebOwner(string account)
    {
        GameSession? owner=null;
        foreach(var row in WebOwners())
        {
            if(row.Account.Account!=account)continue;
            if(owner!=null)throw new InvalidDataException("账号正在切换连接，请刷新后重试。");
            owner=row.Session;
        }
        return owner;
    }

    private (GameSession Owner,RouteContext Connection,LocalAccountSnapshot Account,LocalGmSelection Target)?
        FindSceneTarget(string account,ushort character)
    {
        if(FindWebOwner(account) is not {} owner || route?.Invoke(owner) is not {} connection
            || !ReferenceEquals(connection.Session,owner))return null;
        var snapshot=owner.Snapshot;
        if(!snapshot.Active || snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} role} current
            ||role.Id!=character||!LocalEntryRules.Owns(current,owner.Id,account))return null;
        return (owner,connection,current,new(owner.Id,account,character,current.Epoch,snapshot.Get<LocalChannelState>()?.SelectionGeneration));
    }

    internal (bool AccountOnline,bool Online) Presence(string account,ushort character)
    {
        var owner=FindWebOwner(account);
        return (owner!=null,owner?.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==character);
    }

    public bool IsCharacterOnline(string account,ushort character)=>Presence(account,character).Online;

    internal sealed class WebPresence
    {
        private readonly Dictionary<string,ushort?> selected=new(StringComparer.Ordinal);
        internal void Add(LocalAccountSnapshot account)=>selected[account.Account]=account.Selected?.Id;
        internal bool AccountOnline(string account)=>selected.ContainsKey(account);
        internal bool Online(string account,ushort character)=>selected.GetValueOrDefault(account)==character;
    }

    internal WebPresence OnlineRoster()
    {
        var presence=new WebPresence();
        foreach(var row in WebOwners())presence.Add(row.Account);
        return presence;
    }
}
