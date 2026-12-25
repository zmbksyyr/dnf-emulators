namespace Serve100.Game;

public enum LocalAccountFriendState : byte { Incoming,Outgoing,Friend }
public sealed record LocalFriendGroup(byte Icon,string Name);
public sealed record LocalAccountFriend(long Id,LocalAccountFriendState State,byte Group=0,string Memo="",string Message="",long Expires=0);
public sealed record LocalAccountFriendEdit(ushort Opcode,string Name="",byte Group=0,string Memo="",string Message="",byte Action=0,
    LocalFriendGroup[]? Groups=null);
public sealed record LocalAccountFriendResult(ushort Error,string Name="",string PeerAccount="",string OwnerName="");
public sealed record LocalAccountFriendRow(LocalAccountFriend Contact,string Account,string Name,LocalSocialCharacter Character,long OfflineSince);
public sealed record LocalAccountFriendView(LocalFriendGroup[] Groups,LocalAccountFriendRow[] Rows);

/// <summary>使用原生账号编号关联双方，换角色、改登录名不影响关系。双方的分组和备注各自保存。</summary>
public sealed class LocalAccountFriends
{
    public LocalFriendGroup[] Groups {get;set;}=[new(0,"我的好友"),new(1,"组队好友"),new(2,"公会好友"),new(3,"其他")];
    public List<LocalAccountFriend> Contacts {get;set;}=[];
    public long OfflineSince {get;set;}
    public ushort LastActor {get;set;}

    public void Expire(long now)=>Contacts.RemoveAll(c=>c.State!=LocalAccountFriendState.Friend&&c.Expires<=now);

    public ushort Edit(long owner,long peer,LocalAccountFriends other,LocalAccountFriendEdit edit,long now)
    {
        const LocalAccountFriendState incoming=LocalAccountFriendState.Incoming,outgoing=LocalAccountFriendState.Outgoing,
            friend=LocalAccountFriendState.Friend;
        var mine=Contacts.SingleOrDefault(c=>c.Id==peer);
        var theirs=other.Contacts.SingleOrDefault(c=>c.Id==owner);
        bool full=Contacts.Count(c=>c.State==friend)>=100||other.Contacts.Count(c=>c.State==friend)>=100;
        switch(edit.Opcode)
        {
            case 1431:
                if(mine?.State==friend)return 18;
                if(mine!=null||theirs!=null)return 20;
                if(full)return 4;
                if(Contacts.Count(c=>c.State==outgoing)>=50||other.Contacts.Count(c=>c.State==incoming)>=50)return 95;
                long expires=now+7*86400;
                Contacts.Add(new(peer,outgoing,edit.Group,edit.Memo,edit.Message,expires));
                other.Contacts.Add(new(owner,incoming,Message:edit.Message,Expires:expires));
                break;
            case 1432:
                if(mine?.State!=incoming||theirs?.State!=outgoing)return 21;
                if(full)return 4;
                Contacts[Contacts.IndexOf(mine)]=new(peer,friend,edit.Group,edit.Memo);
                other.Contacts[other.Contacts.IndexOf(theirs)]=new(owner,friend,theirs.Group,theirs.Memo);
                break;
            case 1433 or 1434:
                if((edit.Opcode,edit.Action,mine?.State,theirs?.State) is not
                    ((1433,0,friend,friend) or (1434,4,incoming,outgoing) or (1434,5,outgoing,incoming)))return 21;
                Contacts.Remove(mine!);other.Contacts.Remove(theirs!);
                break;
            case 1435:
                if(mine?.State!=friend)return 21;
                Contacts[Contacts.IndexOf(mine)]=mine with {Group=edit.Group,Memo=edit.Memo};
                break;
            default:return 20;
        }
        return 0;
    }
}
