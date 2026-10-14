using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalMainlineQuestDrops
{
    // Current PVF mainline collection quests whose monster sources are supported.
    // Repeated passive sources3545/3735 use an explicit once-per-room/template local policy.
    private static readonly ImmutableHashSet<ushort> Supported=[3229,3233,3284,3291,3293,3297,3453,3459,3481,3489,
        3524,3545,3594,3597,3632,3635,3661,3668,3669,3710,3735,3747,6925];
    internal static ImmutableArray<LocalQuestDropRule> Parse(ushort id,string grade,LocalQuestKind kind,
        ImmutableArray<LocalQuestItemRequirement> materials,string text)
    {
        var result=ImmutableArray.CreateBuilder<LocalQuestDropRule>();
        foreach(string tag in new[]{"monster reward item","enemy reward item"})
        {
            var blocks=LocalGameplayResourceText.Blocks(text,tag);if(blocks.Length==0)continue;
            if(!Supported.Contains(id)||grade!="epic"||kind!=LocalQuestKind.Seeking)
                throw new InvalidDataException("Quest drop owner is outside the verified mainline collection scope");
            if(blocks.Length!=1||Regex.Matches(text,@"(?im)^\[/"+Regex.Escape(tag)+@"\]\s*$").Count!=1)throw new InvalidDataException("Duplicate quest drop declaration");
            var values=LocalGameplayResourceText.Integers(blocks[0]);int width=tag=="monster reward item"?7:8;
            if(values.IsEmpty||values.Length%width!=0||values.Length/width>64)
                throw new InvalidDataException("Quest drop declaration must contain complete bounded rows");
            foreach(var raw in values.Chunk(width))
            {
                int offset=width-6,enemy=width==7?1:raw[1];
                if(raw[0]<=0||enemy is not (1 or 2 or 3)||raw[offset] is 0 or <-1||raw[offset+1] is not (-1 or 0)
                    ||raw[offset+2]<=0||raw[offset+3] is <1 or >100||raw[offset+4] is <0 or >100||raw[offset+5]<-1
                    ||!materials.Any(m=>m.Template==raw[offset+2]))
                    throw new InvalidDataException("Quest drop row has an unsupported source, probability, cap or collection item");
                result.Add(new((uint)raw[0],(byte)enemy,raw[offset],raw[offset+1],(uint)raw[offset+2],(uint)raw[offset+3],(byte)raw[offset+4],raw[offset+5]));
            }
        }
        if(result.Count>64)throw new InvalidDataException("Quest drop combined row count exceeds capacity");
        return result.ToImmutable();
    }
}
