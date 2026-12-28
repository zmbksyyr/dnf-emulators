using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private static ImmutableArray<LocalQuestTarget> StoryContinuationTargets(ushort id,string text)
    {
        var targets=Targets(text,"target character");
        // Local compatibility policy for the ordinary, already-awakened story
        // branch of "The lingering ominous feeling". Retain the first-stage
        // qualification after later awakenings; never reopen its award branch.
        // Raw identity freezes prerequisites, collisions, objectives and rewards.
        string? expected=id switch
        {
            3357=>"247CCA0569692275E973998BE5B015359673F8D42837394D20A3B8DDD8FF9C3B",
            3362=>"624986153409ADC6055CB264D98459B7658933D7EF119202973F5D1C49978AA9",
            3367=>"A623ED2A7F8F87A57E69B4602B3801F34F6815197F1333753B3FFE25796BED42",
            3372=>"B1BB3AC204F536E151E10FC30EE0173498841F4601780C428EFB4C12231A4014",
            3377=>"C42ED53CFD781B2A5BA049EFBC7EF884BDFE6B8208CF4FCA4F13A3458D07FAB8",
            3382=>"158C35FF8F68F8703460A14CD42E31A71C90070649A2E24E9656BA2D7F45BB2B",
            3387=>"3E4A57EFD509FEB76694A55E71C8A758896CB443FAC60F1E1581A6AEC1198053",
            3392=>"660DD67024ECE54C099180CBC6C3A641D663B21DE9E5F83C9B8CA0999C47339C",
            3398=>"EAE22500D202BB589EE93CC25A4B0A9E3782C4328D3DF4BF469C94E18221115D",
            3403=>"0EF6B0FEF1C92B6663D0B51FAF6805C816FEA1D7651BF08252D5722D80BC17D3",
            3408=>"0D8D984ABF097A7AE42114928A4696733C4593C36D778918A9F53156DE5D38EE",
            3413=>"19C741CA90CE48DD517DF4DBDD1AB68323B27999953BC9ED0241C0C807B49F3F",
            3418=>"17D18904DFF0138251583DCEFC75CFFBD74E192F424E0561161AF07B76E8A106",
            6875=>"DA171365763CEFA70A3E7318B3E1A32A487525A3501BCDD23CB0FD994D77A78C",
            _=>null
        };
        if(expected is null||!Serve100.Game.ResourcePins.Matches(Hash(text),expected,"story-continuation#"+id))return targets;
        return targets.SelectMany(t=>t.Awakening==1
            ?new[]{t,t with {Awakening=2},t with {Awakening=3}}:new[]{t}).ToImmutableArray();
    }
}
