using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfCashPackageUse
{
    internal static LocalCashPackageOffer? Prepare(CommerceResourceTexts resources)
    {
        const uint source=490709749;
        string? path=resources.TryResolve("stackable",source);if(path is null)return null;
        string definition=resources.Text(path);
        var contents=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(definition,"package data"));
        if(!contents.SequenceEqual(new double[]{490709750,1,490709751,2,490709752,1}))
            throw new InvalidDataException("Autumn package reward list differs from the supported complete acquisition contract");
        var grants=ImmutableArray.CreateBuilder<LocalCashPackageContent>();
        for(int i=0;i<contents.Length;i+=2)
        {
            uint id=checked((uint)contents[i]);string? rewardPath=resources.TryResolve("stackable",id);
            if(rewardPath is null)return null;
            grants.Add(new(ParseReward(id,resources.Text(rewardPath),resources.Hash(rewardPath)),checked((uint)contents[i+1])));
        }
        return new(LocalPvfCashPackageTemplates.Parse(source,definition,resources.Hash(path)),grants.ToImmutable());
    }

    internal static LocalItemTemplate ParseReward(uint id,string definition,string hash)
    {
        definition=definition.Replace("\r","");
        string type=id switch {490709750=>"`[waste]` 0",490709751 or 490709752=>"`[expert town potion]` 0",_=>throw new InvalidDataException("Unsupported cash package reward")};
        if(CommerceResourceTexts.Section(definition,"stackable type").Trim()!=type
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[account]`"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`")
            throw new InvalidDataException("Cash package reward type or account binding differs");
        string raw=CommerceResourceTexts.Section(definition,"expiration date").Trim().Trim('`');
        if(!DateTime.TryParseExact(raw,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
            throw new InvalidDataException("Cash package reward absolute expiry is absent");
        long expiry=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        double level=CommerceResourceTexts.Number(definition,"minimum level",1),limit=CommerceResourceTexts.Number(definition,"stack limit",uint.MaxValue);
        if(level is <1 or >255 || level!=Math.Truncate(level) || limit is <1 or >uint.MaxValue || limit!=Math.Truncate(limit))
            throw new InvalidDataException("Cash package reward level or stack limit is invalid");
        var template=new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,(uint)limit,0,(byte)level,ushort.MaxValue,hash)
            {CashPackageReward=true,ResourceExpiration=expiry};
        if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Cash package reward template is invalid");
        return template;
    }
}
