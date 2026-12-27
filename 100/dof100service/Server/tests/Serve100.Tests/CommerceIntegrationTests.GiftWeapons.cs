using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static void ActualGiftWeapons(PvfResourceProvider resources)
    {
        var catalog=new LocalPvfGiftBoxCatalog(resources);
        catalog.Prepare([10004493u,10314580u,10320669u,490014432u,101000858u]);
        foreach(uint id in new uint[]{400990032,400990033})
        {
            var trial=catalog.Templates[id];
            Check.Equal(86400u,trial.RelativeLifetimeSeconds);
            Check.True(trial.WeaponQualification.Jobs.Any(r=>r.Skill==83));
            Check.Equal(GiftNow.AddDays(1).ToUnixTimeSeconds(),LocalGiftBoxRules.Grant(trial,1,GiftNow).Attributes.ExpiresAt!.Value);
            var text=resources.ReadText(resources.ReadCommerceIndex("equipment").Entries[id],1048576);
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,true,text+"\n[usable period]\n2\n",Hash));
        }
        var original=catalog.Templates[101000858u];
        var weapons=new HashSet<uint>();
        foreach(uint boxId in new uint[]{10314580,10320669,490014432})
        {
            var box=catalog.Get(boxId)!;
            foreach(var category in box.Categories)
            {
                Check.True(category.UnavailableReason is null,category.UnavailableReason??"");
                foreach(var reward in category.Rewards)
                {
                    Check.True(reward.Template is not null,reward.UnavailableReason??reward.TemplateId.ToString());
                    var copy=reward.Template!;
                    weapons.Add(copy.TemplateId);
                    Check.Equal(reward.TemplateId,copy.TemplateId);
                    Check.Equal(LocalItemKind.Weapon,copy.Kind);
                    Check.Equal((byte)100,copy.MinimumLevel);
                    Check.True(copy.MaximumDurability>0&&copy.UsableJobs!=ushort.MaxValue&&copy.WeaponQualification.Verified);
                    Check.Equal(boxId==10320669?int.MaxValue:GiftNow.AddDays(60).ToUnixTimeSeconds(),
                        LocalGiftBoxRules.Grant(copy,1,GiftNow).Attributes.ExpiresAt!.Value);
                    if(copy.TemplateId is 101000879 or 101001016)
                    {
                        Check.True(copy.ResourceHash!=original.ResourceHash);
                        Check.Equal(original.UsableJobs,copy.UsableJobs);
                        Check.Equal(original.MaximumDurability,copy.MaximumDurability);
                    }
                }
            }
        }
        Check.Equal(74,weapons.Count);
        Check.Equal(8,weapons.Count(id=>!catalog.Templates[id].WeaponQualification.Jobs.IsEmpty));
        Check.True(catalog.Templates[101040606].WeaponQualification.Jobs.Any(r=>r.Skill==95));
        Check.True(catalog.Templates[102030706].WeaponQualification.Jobs.Any(r=>r.Skill==34));
    }
}
