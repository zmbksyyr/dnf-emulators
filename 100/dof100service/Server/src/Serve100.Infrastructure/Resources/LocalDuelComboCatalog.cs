using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalDuelComboCatalog
{
    public static LocalDuelComboRules Load(PvfResourceProvider pvf)
    {
        var rows=new Dictionary<byte,int>();
        var list=pvf.ReadText("etc/pvppracticecombo.lst",1048576);
        foreach(Match file in Regex.Matches(list,@"\d+\s+`(PVPPracticeCombo/[A-Za-z]+\.etc)`",RegexOptions.IgnoreCase))
        {
            var text=pvf.ReadText("etc/"+file.Groups[1].Value.ToLowerInvariant(),1048576);
            // Index in the .lst is not the character job. The combo header carries both job and growth.
            foreach(Match entry in Regex.Matches(text,@"\[combo\]\s+\d+\s+`[^`]*`\s+(\d+)\s+(\d+)\s+\d+"))
            {
                if(!byte.TryParse(entry.Groups[1].Value,out byte job)||job>15
                    ||!byte.TryParse(entry.Groups[2].Value,out byte grow)||grow>5)
                    throw new InvalidDataException("Invalid combination job or growth");
                byte key=(byte)(6*job+grow);
                rows[key]=1+rows.GetValueOrDefault(key);
            }
        }
        // A full sheet has twelve ordinary entries plus the two training lessons. The two
        // unadvanced classes with training-only sheets must not unlock free combinations.
        return new(rows.Where(pair=>pair.Value==14).Select(pair=>pair.Key).ToImmutableHashSet());
    }
}
