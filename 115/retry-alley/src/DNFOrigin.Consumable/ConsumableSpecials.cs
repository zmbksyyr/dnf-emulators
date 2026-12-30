namespace DNFOrigin.Consumable;

/// <summary>
/// Two item families cannot be served by the 79-row matrix alone: they need a host write
/// (character level) or a host UI (equipment target). They are classified here and the host
/// bridge performs the write, so the matrix stays a pure script→plan table.
/// </summary>
public enum ConsumableSpecialKind
{
    None = 0,
    /// <summary>[action type] `[boost up mode capsule]` — e.g. 10403289 全能黄金胶囊.</summary>
    BoostCapsule = 1,
    /// <summary>[equipment amplify reinforcement ticket] — e.g. 10164997 +10 装备增幅券.</summary>
    AmplifyTicket = 2,
}

/// <summary>Who owns the opcode-44 request.</summary>
public enum ConsumableRoute
{
    
    Original = 0,
    /// <summary>The special branch commits (consume + host write) and answers success.</summary>
    Applied = 1,
    /// <summary>The special branch answers a failure/notice packet and consumes nothing.</summary>
    Prompt = 2,
    /// <summary>The special branch was enabled but the request is not eligible; answer failure.</summary>
    Rejected = 3,
}

/// <summary>Level facts the host owns: current cap and the total-experience curve.</summary>
public interface IConsumableLevelFacts
{
    
    byte LevelCap { get; }

    
    long MaximumExperience(byte level);
}

public sealed record StaticLevelFacts(byte LevelCap, Func<byte, long> ExperienceCurve) : IConsumableLevelFacts
{
    public long MaximumExperience(byte level) => ExperienceCurve(level);
}





public sealed record CapsulePlan(
    bool Accepted,
    string Reason,
    string Evidence,
    string Detail,
    byte TargetLevel,
    long TargetExperience,
    bool Consume);

/// <summary>Amplify ticket decision: the ticket needs a chosen equipment, so op 44 must not consume it.</summary>
public sealed record AmplifyPromptPlan(
    bool Prompt,
    string Reason,
    string Evidence,
    string Detail,
    AmplifyTicketPlan? Ticket);

public sealed record ConsumableDispatch(
    ConsumableRoute Route,
    string Reason,
    string Evidence,
    string Detail,
    CapsulePlan? Capsule,
    AmplifyPromptPlan? Amplify)
{
    public bool Consume => Capsule?.Accepted == true || Route == ConsumableRoute.Applied;

    public static ConsumableDispatch Original(string detail = "not a special item") =>
        new(ConsumableRoute.Original, ConsumableReasons.Applied, string.Empty, detail, null, null);
}

/// <summary>
/// Classification + eligibility for the two special families. No host type is referenced here;
/// the caller supplies <see cref="IConsumableLevelFacts"/> and its own clock.
/// </summary>
public static class ConsumableSpecials
{
    public const string BoostCapsuleAction = "[boost up mode capsule]";
    public const string SeriaRoom = "[seria room]";
    public const string AmplifySection = "[equipment amplify reinforcement ticket]";

    public static ConsumableSpecialKind Classify(PvfScript script)
    {
        foreach (var token in script.Tokens("[action type]"))
        {
            if (PvfValue.Normalize(token) == BoostCapsuleAction)
            {
                return ConsumableSpecialKind.BoostCapsule;
            }
        }
        if (script.Has(AmplifySection))
        {
            return ConsumableSpecialKind.AmplifyTicket;
        }
        return ConsumableSpecialKind.None;
    }

    




    public static CapsulePlan PlanCapsule(
        PvfScript script,
        ConsumableUseRequest request,
        IConsumableLevelFacts facts,
        bool ignoreExpiration,
        DateTimeOffset now)
    {
        var action = script.First("[action type]");
        var evidence = $"{script.Path}:{action?.Line ?? 1}";

        if (request.Count != 1)
        {
            return new CapsulePlan(false, ConsumableReasons.BadCount, evidence, $"count {request.Count}", 0, 0, false);
        }
        var minLevel = script.Int("[minimum level]") ?? 0;
        if (request.CharacterLevel < minLevel)
        {
            return new CapsulePlan(false, ConsumableReasons.LevelTooLow, $"{script.Path}:{script.First("[minimum level]")!.Line}",
                $"level {request.CharacterLevel} < {minLevel}", 0, 0, false);
        }
        var jobs = script.Tokens("[usable job]").Select(PvfValue.Normalize).Where(v => v.StartsWith('[')).ToArray();
        if (jobs.Length > 0 && !jobs.Contains("[all]") && !jobs.Contains(request.Job))
        {
            return new CapsulePlan(false, ConsumableReasons.JobForbidden, $"{script.Path}:{script.First("[usable job]")!.Line}",
                $"job {request.Job} not in [{string.Join(',', jobs)}]", 0, 0, false);
        }
        var characterTypes = script.Tokens("[allowed charac type]").Select(PvfValue.Normalize)
            .Select(type => type.Trim('[', ']').Trim().ToLowerInvariant()).ToArray();
        if (characterTypes.Length > 0
            && (characterTypes.Any(type => type is not "odyssey" and not "all")
                || (characterTypes.Contains("odyssey") && !request.OdysseyCharacter)))
        {
            return new CapsulePlan(false, ConsumableReasons.CharacterTypeForbidden,
                $"{script.Path}:{script.First("[allowed charac type]")!.Line}",
                $"character type {string.Join(',', characterTypes)} does not permit this character", 0, 0, false);
        }
        var places = script.Tokens("[action usable place]").Select(PvfValue.Normalize).Where(v => v.StartsWith('[')).ToArray();
        if (places.Length > 0 && !places.Contains(request.Place))
        {
            return new CapsulePlan(false, ConsumableReasons.WrongPlace, $"{script.Path}:{script.First("[action usable place]")!.Line}",
                $"place {request.Place} not in [{string.Join(',', places)}]", 0, 0, false);
        }
        if (places.Contains(SeriaRoom) && request.Place != SeriaRoom)
        {
            return new CapsulePlan(false, ConsumableReasons.WrongPlace, $"{script.Path}:{script.First("[action usable place]")!.Line}",
                "boost-up capsule is [seria room] only; host place was mapped to " + request.Place, 0, 0, false);
        }
        if (!ignoreExpiration)
        {
            var expiry = script.First("[expiration date]");
            var token = expiry?.Tokens().FirstOrDefault();
            if (expiry is not null && token is not null
                && DateTime.TryParse(PvfValue.Normalize(token), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var fixedDate)
                && now.ToOffset(TimeSpan.FromHours(8)).DateTime >= fixedDate)
            {
                return new CapsulePlan(false, ConsumableReasons.Expired, $"{script.Path}:{expiry.Line}",
                    $"expired {fixedDate:yyyy-MM-dd HH:mm}", 0, 0, false);
            }
        }
        var cap = facts.LevelCap;
        if (cap < 2)
        {
            return new CapsulePlan(false, ConsumableReasons.ConfigMissing, evidence, $"level cap {cap}", 0, 0, false);
        }
        if (request.CharacterLevel >= cap)
        {
            return new CapsulePlan(false, ConsumableReasons.AtLevelCap, evidence,
                $"level {request.CharacterLevel} already at cap {cap}", 0, 0, false);
        }
        long targetExperience;
        try
        {
            targetExperience = checked(facts.MaximumExperience((byte)(cap - 1)) + 1);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            return new CapsulePlan(false, ConsumableReasons.ConfigMissing, evidence, ex.Message, 0, 0, false);
        }
        if (targetExperience <= 0)
        {
            return new CapsulePlan(false, ConsumableReasons.ConfigMissing, evidence, $"experience at cap {targetExperience}", 0, 0, false);
        }
        return new CapsulePlan(true, ConsumableReasons.Applied, evidence,
            $"level {request.CharacterLevel} -> {cap}, experience -> {targetExperience}", cap, targetExperience, true);
    }

    /// <summary>
    /// op 44 on an amplification ticket: the client must open the amplification UI and send
    /// (1,80) with source slot + target equipment. Nothing is consumed here.
    /// </summary>
    public static AmplifyPromptPlan PlanAmplify(PvfScript script, ConsumableUseRequest request)
    {
        var section = script.First(AmplifySection);
        var evidence = $"{script.Path}:{section?.Line ?? 1}";
        if (request.Count != 1)
        {
            return new AmplifyPromptPlan(false, ConsumableReasons.BadCount, evidence, $"count {request.Count}", null);
        }
        AmplifyTicketPlan ticket;
        try
        {
            ticket = AmplifyTicketParser.Parse(script);
        }
        catch (ConsumableFormatException ex)
        {
            return new AmplifyPromptPlan(false, ConsumableReasons.UnknownStructure, $"{ex.Path}:{ex.Line}", ex.Message, null);
        }
        return new AmplifyPromptPlan(true, ConsumableReasons.RequiresTarget, evidence,
            $"needs target equipment: level={ticket.TargetLevel} rate={ticket.RatePercent}% mode={ticket.Mode}; use the amplification UI (C2S 1,80)", ticket);
    }
}

/// <summary>
/// Routes one op-44 request: special branches first, otherwise the caller keeps the request.
/// Pure function so the whole switch matrix is unit-testable without a server.
/// </summary>
public static class ConsumableDispatcher
{
    public static ConsumableDispatch Dispatch(
        PvfScript script,
        ConsumableUseRequest request,
        ConsumableOptions options,
        IConsumableLevelFacts facts,
        DateTimeOffset now)
    {
        switch (ConsumableSpecials.Classify(script))
        {
            case ConsumableSpecialKind.BoostCapsule:
                if (!options.EnableCapsule)
                {
                    return ConsumableDispatch.Original("DFO_CONSUMABLE_CAPSULE is off");
                }
                var capsule = ConsumableSpecials.PlanCapsule(script, request, facts, options.IgnoreExpiration, now);
                return capsule.Accepted
                    ? new ConsumableDispatch(ConsumableRoute.Applied, capsule.Reason, capsule.Evidence, capsule.Detail, capsule, null)
                    : new ConsumableDispatch(ConsumableRoute.Rejected, capsule.Reason, capsule.Evidence, capsule.Detail, capsule, null);

            case ConsumableSpecialKind.AmplifyTicket:
                if (!options.EnableAmplify)
                {
                    return ConsumableDispatch.Original("DFO_CONSUMABLE_AMPLIFY is off");
                }
                var amplify = ConsumableSpecials.PlanAmplify(script, request);
                return amplify.Prompt
                    ? new ConsumableDispatch(ConsumableRoute.Prompt, amplify.Reason, amplify.Evidence, amplify.Detail, null, amplify)
                    : new ConsumableDispatch(ConsumableRoute.Rejected, amplify.Reason, amplify.Evidence, amplify.Detail, null, amplify);

            default:
                return ConsumableDispatch.Original();
        }
    }
}
