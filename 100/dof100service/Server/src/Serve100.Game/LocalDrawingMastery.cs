using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<string,int>? DrawingExperience {get;init;}
}

public sealed record LocalDrawingSkillRules(ImmutableArray<(int Experience,int Level)> Limits,int ExperienceGain,int LevelGap);

public static class LocalDrawingMastery
{
    private static (int Rank,int Experience) Progress(LocalCharacter character,LocalDrawingRecipe recipe)
    {
        var rules=recipe.SkillRules;
        if(rules is null||rules.Limits.IsDefaultOrEmpty||recipe.MakingLevel<1||recipe.MakingLevel>rules.Limits.Length
            ||string.IsNullOrWhiteSpace(recipe.Profession))
            throw new InvalidDataException("缺少设计图制作熟练度规则。");
        int xp=character.Gameplay.DrawingExperience?.GetValueOrDefault(recipe.Profession)??0;
        if(xp<0||xp>rules.Limits[^1].Experience)throw new InvalidDataException("制作熟练度记录异常。");
        for(int i=rules.Limits.Length-1;i>=0;i--)
            if(character.Level>=rules.Limits[i].Level&&xp>=rules.Limits[i].Experience)return (i+1,xp);
        return (0,xp);
    }

    public static void Require(LocalCharacter character,LocalDrawingRecipe recipe)
    {
        if(character.Level<recipe.MinimumLevel)throw new InvalidDataException($"使用这张设计图需要角色达到 {recipe.MinimumLevel} 级。");
        if(character.Job>=16||(recipe.JobMask&(1<<character.Job))==0)throw new InvalidDataException("当前职业不能使用这张设计图。");
        if(recipe.MakingLevel==0)return;
        int rank=Progress(character,recipe).Rank;
        if(rank>=recipe.MakingLevel)return;
        string name=recipe.Profession switch
        {
            "weapon"=>"武器","cloth"=>"布甲","leather"=>"皮甲","larmor"=>"轻甲","harmor"=>"重甲","plate"=>"板甲",
            "wrist"=>"手镯","amulet"=>"项链","ring"=>"戒指","support"=>"辅助装备","magic stone"=>"魔法石",_=>"该类别"
        };
        throw new InvalidDataException($"{name}制作熟练度需要 {recipe.MakingLevel} 级，当前 {rank} 级。");
    }

    // 与物品变更一起提交。失败、无熟练度要求及等级差达到表中上限的制作不涨经验。
    public static LocalCharacter Advance(LocalCharacter character,LocalDrawingRecipe recipe,bool success)
    {
        if(!success||recipe.MakingLevel==0)return character;
        Require(character,recipe);
        var (rank,xp)=Progress(character,recipe);
        var rules=recipe.SkillRules!;
        int limit=rules.Limits[^1].Experience;
        if(rank-recipe.MakingLevel>=rules.LevelGap||xp>=limit)return character;
        var updated=(character.Gameplay.DrawingExperience??ImmutableDictionary<string,int>.Empty)
            .SetItem(recipe.Profession,Math.Min(limit,checked(xp+rules.ExperienceGain)));
        return character with {Gameplay=character.Gameplay with {DrawingExperience=updated}};
    }
}
