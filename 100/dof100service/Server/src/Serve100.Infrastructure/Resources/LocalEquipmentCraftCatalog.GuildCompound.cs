using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private bool _guildCompoundPrepared;

    public void PrepareGuildCompound()
    {
        if(_guildCompoundPrepared)return;
        lock(_preparationGate)
        {
            if(_guildCompoundPrepared)return;
            // Resolve every native result candidate before any compound can commit.
            var ids=new HashSet<uint>();
            for(int grade=0;grade<=3;grade++)
                foreach(uint id in LocalEquipmentCraftRules.GuildCompoundCandidates(true,grade))ids.Add(id);
            foreach(int grade in new[]{0,1,2,3,6})
                foreach(uint id in LocalEquipmentCraftRules.GuildCompoundCandidates(false,grade))ids.Add(id);
            _textureItems!.Prepare(ids);
            foreach(uint id in ids)
            {
                var template=_textureItems.Get(id)??throw new InvalidDataException("Guild compound PVF candidate is unavailable: "+id);
                bool gem=LocalMedalInventory.IsGem(template);
                if(gem!=(id<100000) || !gem && !LocalMedalInventory.IsMedal(template))
                    throw new InvalidDataException("Guild compound PVF candidate has the wrong family: "+id);
                if(LocalEquipmentCraftRules.GuildCompoundGrade(id,gem)<0)
                    throw new InvalidDataException("Guild compound PVF candidate has no grade: "+id);
            }
            _guildCompoundPrepared=true;
        }
    }

    public LocalItemTemplate? GuildCompoundTemplate(uint templateId)
    {
        PrepareGuildCompound();
        return _textureItems!.Get(templateId);
    }
}
