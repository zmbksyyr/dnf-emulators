using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    private LocalAvatarPresetTicket? _avatarPresetTicket;
    public LocalAvatarPresetTicket? GetAvatarPresetTicket(uint id)
    {
        if(id!=LocalAvatarPresetRules.TicketId)return null;
        lock(_templateGate)
        {
            if(_avatarPresetTicket is not null)return _avatarPresetTicket;
            if(_resources.TryResolve("stackable",id) is not {} path)return null;
            var script=new GiftResourceScript(_resources.Text(path));
            if(script.Tags("action type") is not ["add avatar preset"]||script.Tags("stackable type") is not ["etc"]
                ||script.Places() is not ["village"]||script.Scalar("use action packet",1)!=0)return null;
            return _avatarPresetTicket=new(script.Scalar("cool time",0));
        }
    }
}
