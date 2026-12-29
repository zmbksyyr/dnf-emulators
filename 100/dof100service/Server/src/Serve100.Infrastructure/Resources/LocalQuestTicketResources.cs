using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Parses only the ticket resource already reached by bounded commerce preparation.</summary>
public static class LocalQuestTicketResources
{
    private static readonly ImmutableDictionary<string,(LocalQuestTicketKind Kind,uint Action)> Actions=
        new Dictionary<string,(LocalQuestTicketKind,uint)>
        {
            ["first awaken clear"]=(LocalQuestTicketKind.FirstAwakening,119),
            ["second awaken clear"]=(LocalQuestTicketKind.SecondAwakening,122),
            ["third awaken clear"]=(LocalQuestTicketKind.ThirdAwakening,241),
            ["any quest clear"]=(LocalQuestTicketKind.AnyQuest,130),
            ["quest clear"]=(LocalQuestTicketKind.Quest,77),
            ["achievement quest clear"]=(LocalQuestTicketKind.Achievement,99),
            ["all quest clear"]=(LocalQuestTicketKind.All,101),
            ["assist quest clear"]=(LocalQuestTicketKind.Assist,137),
            ["epic quest clear"]=(LocalQuestTicketKind.Epic,181),
            ["side quest clear"]=(LocalQuestTicketKind.Side,183),
            ["gm quest clear"]=(LocalQuestTicketKind.Gm,171),
            ["lv clear"]=(LocalQuestTicketKind.LevelClear,182)
        }.ToImmutableDictionary(StringComparer.Ordinal);

    public static bool IsTicket(string definition)
    {
        var script=new GiftResourceScript(definition);
        var action=Regex.Match(script.Section("action type"),@"\A`\[([^\]]+)\]`(?:\s|\z)");
        return action.Success&&Actions.ContainsKey(action.Groups[1].Value);
    }

    public static LocalQuestTicketDefinition Parse(uint id,string definition,string resourceHash)
    {
        var script=new GiftResourceScript(definition);
        var action=Regex.Match(script.Section("action type"),@"\A`\[([^\]]+)\]`(?<arguments>(?:\s+\d+)*)\z");
        if(!action.Success||!Actions.TryGetValue(action.Groups[1].Value,out var policy))
            throw new InvalidDataException("Quest ticket action is unknown");
        var arguments=GiftResourceScript.Integers(action.Groups["arguments"].Value.Trim(),allowEmpty:true).ToImmutableArray();
        bool shape=policy.Kind switch
        {
            LocalQuestTicketKind.FirstAwakening=>arguments.SequenceEqual(new uint[]{1})||arguments.SequenceEqual(new uint[]{1,1}),
            LocalQuestTicketKind.SecondAwakening=>arguments.SequenceEqual(new uint[]{0})||arguments.SequenceEqual(new uint[]{0,1}),
            LocalQuestTicketKind.ThirdAwakening=>arguments.SequenceEqual(new uint[]{0}),
            LocalQuestTicketKind.AnyQuest=>arguments.Length is >0 and <=511&&arguments.All(n=>n is >0 and <30000)&&arguments.Distinct().Count()==arguments.Length,
            LocalQuestTicketKind.Epic or LocalQuestTicketKind.LevelClear=>arguments.Length==1&&arguments[0] is >0 and <=255,
            _=>arguments.IsEmpty
        };
        if(!shape)throw new InvalidDataException("Quest ticket action arguments are unsupported");
        uint maximum=script.Scalar("maximum level",255,255);
        var denied=GiftResourceScript.Numbers(script.Section("unable use grow type"));
        var materials=GiftResourceScript.Numbers(script.Section("need material"));
        return new(id,policy.Kind,resourceHash,(byte)script.Scalar("minimum level",1,255),maximum==0?(byte)255:(byte)maximum,
            script.JobMask("usable job") is var jobs&&jobs==0?ushort.MaxValue:jobs,script.Places(),
            script.Scalar("cool time",0),arguments,script.Scalar("use action packet",0)==1,policy.Action)
        {
            ImpossibleJobs=script.JobMask("impossible jobs"),ImpossibleContents=[..script.Tags("impossible contents")],
            UnableUseGrowTypes=[..denied.Chunk(2).Where(row=>row is [>=0 and <=15,>=0 and <=5]).Select(row=>((byte)row[0],(byte)row[1]))],
            PurchaseMaterials=[..materials.Chunk(2).Where(row=>row is [>0 and <=uint.MaxValue,>0 and <=uint.MaxValue])
                .Select(row=>new LocalQuestItemRequirement((uint)row[0],(uint)row[1]))]
        };
    }
}
