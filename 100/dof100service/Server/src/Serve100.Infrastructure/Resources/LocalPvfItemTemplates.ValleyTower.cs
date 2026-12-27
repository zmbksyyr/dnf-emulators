using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    /// <summary>准备亡者峡谷各塔的奖励模板，返回客户端资源里缺少的编号。缺一个不影响其余奖励。</summary>
    public uint[] PrepareValleyTowers()
    {
        var ids=LocalValleyRewards.TemplateIds.ToArray();
        var additional=new List<LocalItemTemplate>();
        var missing=new List<uint>();
        foreach(uint id in ids)
        {
            try
            {
                Prepare([id]);
                if(Get(id) is not null)continue;
                string? path=_resources.TryResolve("equipment",id);
                bool equipment=path is not null;
                path??=_resources.TryResolve("stackable",id);
                if(path is null){missing.Add(id);continue;}
                var text=_resources.Text(path);
                var tokens=HasQualificationField(text)?_resources.WeaponRequirementTokens(path):null;
                if(ParseGm(id,equipment,text,_resources.Hash(path),tokens) is {} template)additional.Add(template);
                else missing.Add(id);
            }
            catch(InvalidDataException){missing.Add(id);}
        }
        RegisterGiftTemplates(additional);
        return missing.ToArray();
    }
}
