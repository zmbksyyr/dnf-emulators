#nullable enable
using System;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// [SERVER_POLICY] A stable installation epoch for authored windows on the pinned local build.
/// No moving origin, system clock change or shift of relative durations, manual schedules,
/// weekly resets, edition identities, progress keys or claim receipts.
/// </summary>
public sealed class Cn115LocalActivityCalendar
{
    public const string Version="local-cn562170-r615";
    public const string Baseline="a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    public static readonly TimeSpan Zone=TimeSpan.FromHours(8);
    public static readonly DateTimeOffset Anchor=new(2026,12,15,6,0,0,Zone);
    private Cn115LocalActivityCalendar() { }
    public DateTimeOffset? InstalledDay { get; private set; }

    // [SERVER_POLICY] Production replay uses a persisted game day, not the build
    // date. A restart must not reset missions, claim keys or relative item TTLs.
    public void BindInstallation(string databasePath, DateTimeOffset now)
    {
        string path = databasePath + ".activity-day";
        var day = new DateTimeOffset(now.ToOffset(Zone).AddHours(-6).Date.AddHours(6), Zone);
        if (!File.Exists(path))
        {
            string temp = path + ".new";
            File.WriteAllText(temp, day.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            File.Move(temp, path);
        }
        var installed = DateTimeOffset.FromUnixTimeSeconds(long.Parse(File.ReadAllText(path).Trim(), CultureInfo.InvariantCulture)).ToOffset(Zone);
        if (installed.TimeOfDay != TimeSpan.FromHours(6)) throw new InvalidDataException("Invalid local activity day");
        InstalledDay = installed;
        replayDay = day;
    }
    private DateTimeOffset replayDay;

    public static Cn115LocalActivityCalendar? For(string? fingerprint,bool isolated,int offsetMinutes) =>
        isolated && offsetMinutes==480 && string.Equals(fingerprint,Baseline,StringComparison.OrdinalIgnoreCase) ? new() : null;

    public sealed record Projection(long OriginalStart,long OriginalEnd,long Start,long End,bool InclusiveEnd)
    {
        public long ShiftSeconds=>Start-OriginalStart;
        public bool Contains(long now)=>Start<=now && (InclusiveEnd ? now<=End : now<End);
        public long ExpiresAt=>InclusiveEnd && End<long.MaxValue ? End+1 : End;
        public string Policy=>Version;
    }

    public Projection Resolve(long start,long end,bool inclusiveEnd)
    {
        if(end<start || (!inclusiveEnd && end==start))throw new ArgumentOutOfRangeException(nameof(end));
        var a=DateTimeOffset.FromUnixTimeSeconds(start).ToOffset(Zone);
        var b=DateTimeOffset.FromUnixTimeSeconds(end).ToOffset(Zone);
        if (InstalledDay is {} installed && b < installed)
        {
            // The same original interval is used for the list, missions, pass and rewards.
            // Only restart an elapsed historical cycle, never pre-complete it.
            long duration = checked(end - start + (inclusiveEnd ? 1 : 0));
            long cycleDays = Math.Max(1L, (duration + 86399L) / 86400L);
            long elapsed = Math.Max(0, (replayDay.Date - installed.Date).Days);
            long cycles = elapsed / cycleDays;
            var origin = installed.AddDays(cycles * cycleDays);
            var starts = new DateTimeOffset(origin.Date + a.TimeOfDay, Zone);
            if (starts > origin) starts = starts.AddDays(-1);
            long shifted = starts.ToUnixTimeSeconds();
            return new(start, end, shifted, checked(shifted + end - start), inclusiveEnd);
        }
        if(b>=Anchor || a>=Anchor)return new(start,end,start,end,inclusiveEnd);
        // Long events keep the weekday and wall clock. Short events keep their time of day.
        // In either case the shift is computed once from the original pair, never from a request.
        int days=(Anchor.Date-a.Date).Days;
        if(end-start>=7*86400)days-=days%7;
        long delta=checked(days*86400L);
        return new(start,end,checked(start+delta),checked(end+delta),inclusiveEnd);
    }

    // [SERVER_POLICY] Ignore a historical absolute script cutoff only when it is
    // the sole deadline. A different per-instance timestamp is an independent
    // duration and must still be checked. Do not rewrite the saved item or clock.
    public bool IsItemExpired(ReadOnlySpan<byte> state, DateTime? scriptEnd, DateTimeOffset now)
    {
        if(state.Length!=212)throw new ArgumentException("Unexpected inventory state",nameof(state));
        if(scriptEnd is DateTime original)
        {
            var deadline=new DateTimeOffset(DateTime.SpecifyKind(original,DateTimeKind.Unspecified),Zone);
            if(deadline<Anchor)
            {
                var instance=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(state[Cn115ItemExpiration.Offset..]);
                if(instance==deadline.ToUnixTimeSeconds())return false;
                scriptEnd=null;
            }
        }
        return Cn115ItemExpiration.IsExpired(state,scriptEnd,now,permanent:false);
    }

    // [SERVER_POLICY] An action date is the end of the granted cosmetic, NOT
    // an inventory deletion date. Old one-sided dates have no recoverable start.
    // Grant a single bounded personal term at first use. Persist the resulting
    // end with the receipt; never project an existing ownership or a replay.
    public const string AuthorizationVersion = "local-cn562170-cosmetic-use-r1";
    public const int HistoricalAuthorizationDays = 30;
    public long ResolveAuthorization(long authoredEnd, DateTimeOffset use)
    {
        if (authoredEnd >= Anchor.ToUnixTimeSeconds() || use < Anchor)
            return authoredEnd;
        return checked(use.ToUnixTimeSeconds() + HistoricalAuthorizationDays * 86400L);
    }

    // [SERVER_POLICY] For the pinned skin tickets with [usable period],
    // the separate source timer runs in days from first inventory delivery.
    // No retroactive renewal of existing rows on login or on failed use.
    public int? SkinSourceDays(uint item) => item switch
    {
        10164635 => 364,
        490008466 => 15,
        490013270 or 490013271 => 30,
        // 10307156: the 30-day source lifetime is separate from the
        // 30-day character entitlement beginning at successful use.
        10305037 or 10305038 or 10305039 => 30,
        _ => null
    };

    // The primary descriptions (490013824, 490020263, 490042345) describe
    // opening ON OR AFTER the authored date, not an expiration or deletion.
    public const string UseWindowVersion = "local-cn562170-use-start-r1";
    public sealed record ItemDates(DateTimeOffset? UsableFrom, DateTimeOffset? Created, DateTimeOffset? UsableUntil = null, int? RelativeDays = null)
    {
        public bool MayUse(DateTimeOffset instant) => (UsableFrom == null || instant >= UsableFrom.Value)
            && (UsableUntil == null || UsableUntil < Anchor || instant < UsableUntil.Value);
        public bool Handles(string tag) => (tag == "[usable datetime]" && UsableFrom.HasValue)
            || (tag == "[create date]" && Created.HasValue)
            || (tag == "[usable period]" && (UsableUntil.HasValue || RelativeDays.HasValue));
    }

    private static DateTimeOffset? ReadItemDate(PvfContentRecord item, string tag)
    {
        if (!item.Sections.TryGetProperty(tag, out JsonElement groups)) return null;
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
            || groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() != 1
            || groups[0][0].ValueKind != JsonValueKind.String
            || !DateTime.TryParseExact(groups[0][0].GetString(), "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime value)
            || value.Year < 1970 || value.Year > 9998)
            throw new InvalidDataException("Invalid package time field " + tag);
        return new DateTimeOffset(value, Zone);
    }

    public DateTimeOffset? AbsoluteUseCutoff(PvfContentRecord item)
    {
        if (item.Sections.TryGetProperty("[usable period]", out var period)
            && period.ValueKind == JsonValueKind.Array && period.GetArrayLength() == 1
            && period[0].ValueKind == JsonValueKind.Array && period[0].GetArrayLength() == 1
            && period[0][0].ValueKind != JsonValueKind.Number)
            return ReadItemDate(item, "[usable period]");
        return null;
    }

    // [SERVER_POLICY] Only these two pinned portable sources are admitted here.
    // Their numeric [usable period] 1 is one local day from first delivery or
    // first migration. The CN212 deadline is saved once and is never renewed.
    // The original numeric client unit remains unproven. Other values fail closed.
    public const string PortableLifetimeVersion = "local-cn562170-portable-day-r1";
    public int? RelativeUseDays(PvfContentRecord item)
    {
        // [SERVER_POLICY] The 10090088 recipe gives a three-day potion instance, not a three-day buff.
        if (item.Id == 10090084)
        {
            var term = PvfUpgradeTicket.Values(item, "[usable period]");
            if (item.Path != "stackable/10090001/10090084.stk" || term.Length != 1 || !term[0].TryGetInt32(out int daysOnReceipt) || daysOnReceipt != 3)
                throw new InvalidDataException("Unexpected recipe potion period");
            return daysOnReceipt;
        }
        // [SERVER_POLICY] These three pinned buff sources have a bounded personal day.
        // A daily-delete marker is interpreted as one day from first delivery/migration.
        // The saved CN212 deadline never renews on login. The original unit is unproven.
        if (item.Id is 10004744 or 10004745 or 490005584)
        {
            var token = PvfUpgradeTicket.Values(item, "[stackable type]");
            var term = PvfUpgradeTicket.Values(item,item.Id == 490005584 ? "[daily delete item]" : "[usable period]");
            string expectedType = item.Id == 10004745 ? "[item upgrad buff amplify upgrade]" : "[item upgrad buff usual upgrade]";
            if (token.Length != 2 || token[0].GetString() != expectedType || term.Length != 1
                || !term[0].TryGetInt32(out int lifetime) || lifetime != 1)
                throw new InvalidDataException("Unverified upgrade buff source lifetime");
            return lifetime;
        }
        if (item.Id is not (10004747 or 10004748)) return Cn115PackageSourceLifetime.Read(item);
        var period = PvfUpgradeTicket.Values(item, "[usable period]");
        var action = PvfUpgradeTicket.Values(item, "[action type]");
        if (period.Length != 1 || period[0].ValueKind != JsonValueKind.Number
            || !period[0].TryGetInt32(out int days) || days != 1
            || action.Length != 3 || action[0].ValueKind != JsonValueKind.String
            || action[0].GetString() != (item.Id == 10004747 ? "[portable upgrade]" : "[portable amplify]")
            || action[1].GetInt32() != 0 || action[2].GetInt32() != 9)
            throw new InvalidDataException("Unverified portable source lifetime");
        return days;
    }

    public ItemDates ReadItemDates(PvfContentRecord item) => new(
        ReadItemDate(item, "[usable datetime]"), ReadItemDate(item, "[create date]"), AbsoluteUseCutoff(item), RelativeUseDays(item));

    // [SERVER_POLICY] The three absolute usable-period sources have no recoverable
    // start date. Grant one bounded 30-day term at first delivery or migration of
    // an unstamped/authored-cutoff row. The CN212 deadline is persisted and never
    // renewed by login, storage, failed use or cleanup. Numeric periods retain
    // their dedicated interpretation. Future absolute cutoffs stay unchanged.
    public const string AbsoluteUseVersion = "local-cn562170-absolute-use-r1";
    public const int HistoricalItemDays = 30;
    public DateTimeOffset? AbsoluteSourceDeadline(PvfContentRecord item, DateTimeOffset delivery)
    {
        var cutoff = AbsoluteUseCutoff(item);
        return cutoff == null ? null : cutoff < Anchor ? delivery.AddDays(HistoricalItemDays) : cutoff;
    }

    // [SERVER_POLICY] The ancient commission box has [total usable count] 1,
    // a daily-use description and a 06:00 reset. Use the existing per-character
    // inventory cooldown transaction, not an in-memory quota or a sliding day.
    public DateTimeOffset? CommissionBoxReset(PvfContentRecord item, DateTimeOffset instant, uint count)
    {
        if (item.Id != 490003933) return null;
        var limit = PvfUpgradeTicket.Values(item, "[total usable count]");
        if (limit.Length != 1 || limit[0].ValueKind != JsonValueKind.Number || !limit[0].TryGetInt32(out int n)
            || n != 1 || count != 1) throw new InvalidDataException("Invalid daily commission box quantity");
        return NextDailyReset(instant);
    }

    internal static bool IsCommissionLetter(uint item) => item is >= 490003298 and <= 490003304 or >= 490003467 and <= 490003473;

    // [SERVER_POLICY] Local server time only. Untimed monthly tags use civil month
    // rollover; the fatigue-month boundary remains 06:00. Daily deletions use the
    // game reset, except the pre-existing personal 24-hour upgrade buff policy.
    // Do not infer expiration from a name, a create date, or an effect end date.
    public DateTime? InventoryReset(PvfContentRecord item, DateTimeOffset delivered)
    {
        var fields = item.Sections;
        bool day = fields.TryGetProperty("[daily delete item]", out _);
        bool month = fields.TryGetProperty("[monthly delete]", out _);
        bool fatigue = fields.TryGetProperty("[fatiguetime monthly delete]", out _);
        if (!day && !month && !fatigue) return null;
        if ((day && (month || fatigue)) || (month && fatigue) || fields.TryGetProperty("[do not delete]", out _))
            return null;
        if (day)
        {
            if (item.Id == 490005584) return null;
            var flag = PvfUpgradeTicket.Values(item, "[daily delete item]");
            if (flag.Length != 1 || flag[0].ValueKind != JsonValueKind.Number ||
                !flag[0].TryGetInt32(out int value) || value != 1) return null;
            return NextDailyReset(delivered).DateTime;
        }
        if (PvfUpgradeTicket.Values(item, month ? "[monthly delete]" : "[fatiguetime monthly delete]").Length != 0)
            return null;
        var local = delivered.ToOffset(Zone).DateTime;
        if (fatigue) return Cn115ItemExpiration.NextMonthlyDeletion(local);
        return new DateTime(local.Year, local.Month, 1).AddMonths(1);
    }

    internal static DateTimeOffset NextDailyReset(DateTimeOffset instant)
    {
        var at = instant.ToOffset(Zone);
        var reset = new DateTimeOffset(at.Date.AddHours(6), Zone);
        return at < reset ? reset : reset.AddDays(1);
    }

    public static bool Inclusive(int id)=>id is Cn115PassActivities.Breaker or Cn115PassActivities.AtInfighter
        or Cn115PassActivities.BoostUpPass or Cn115PassActivities.SnowMageSurfer;
    public static bool IsSeason(int id)=>id is PvfPassEvents.First or PvfPassEvents.Second or PvfPassEvents.Third;
    // Exactly the remaining primary [event period] rows. The five arcade [season period]
    // tags describe internal seasons, not the parent UI lifetime. Never infer them by date.
    public static bool RegistryWindow(int id)=>id is 129 or 323 or 360 or 371 or 374 or 375 or 389 or 425 or 426 or 512
        or 518 or 624 or 753 or 754 or 760 or 778 or 779 or 807 or 861 or 877
        or 878 or 880 or 882 or 885 or 1031 or 1032 or 1035 or 1096 or 2370 or 2532
        or 2692 or 2706 or 2717 or 2718 or 2727 or 2741 or 2743 or 2744 or 2749 or 2750
        or 2753 or 2756 or 2759 or 2760 or 2761 or 2787 or 2832 or 2941 or 2967 or 2968
        or 2969 or 3138 or 3207 or 4163 or 4173;
    public static bool Supported(int id)=>RegistryWindow(id) || Inclusive(id) || IsSeason(id) || id is 388 or 510 or 662 or 2666 or 2833;

    // [SERVER_POLICY] These five [season period] scripts have no [event period].
    // The season is internal to the arcade; it never overrides an operator switch,
    // limits the parent window, supplies an edition id, or authorizes an award.
    public Projection? ResolveArcadeSeason(PvfActivityCatalog.Activity? row)
    {
        if(row is null || !PvfActivityCatalog.IsCnRuntimeRegion(row.Region) ||
           row.PeriodStartsAt is not long start || row.PeriodEndsAt is not long end || end<=start) return null;
        string? path=row.Id switch
        {
            678=>"contents/arcadecenter/popping_8bit/fly.evt",
            1002=>"contents/arcadecenter/runrunrun/runrunrungamescript.cos",
            1003=>"contents/arcadecenter/puzzle/puzzle.cos",
            1004=>"contents/arcadecenter/matching/pandacardmatch.cos",
            1005=>"contents/arcadecenter/bbq/barbequegameevent.cos",
            _=>null
        };
        if(path is null || !string.Equals(path,row.Path,StringComparison.OrdinalIgnoreCase))return null;
        return Resolve(start,end,inclusiveEnd:false);
    }

    public Projection? ResolveRegistry(int id,long start,long end)
    {
        if(!RegistryWindow(id) || end<=start)return null;
        var beginAt=DateTimeOffset.FromUnixTimeSeconds(start).ToOffset(Zone).TimeOfDay;
        var endAt=DateTimeOffset.FromUnixTimeSeconds(end).ToOffset(Zone).TimeOfDay;
        // [SERVER_POLICY] At the 06:00 boundary use a half-open end; the last authored second is inclusive.
        if(beginAt!=TimeSpan.FromHours(6) || (endAt!=TimeSpan.FromHours(6) && endAt!=new TimeSpan(5,59,59)))return null;
        return Resolve(start,end,endAt==new TimeSpan(5,59,59));
    }

    // CTP seasons use the actual day table ending at the event end, not the longer display envelope.
    public PvfPassEvents Project(PvfPassEvents source)=>source with {Passes=source.Passes.Select(Project).ToArray()};
    private static long Stamp(DateTime date)=>new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),Zone).ToUnixTimeSeconds();
    private TimeSpan Shift(DateTime? start,DateTime? end)=>start.HasValue && end.HasValue
        ? TimeSpan.FromSeconds(Resolve(Stamp(start.Value),Stamp(end.Value),false).ShiftSeconds) : TimeSpan.Zero;
    private TimeSpan Shift(DateTimeOffset start,DateTimeOffset end,bool inclusive)=>
        TimeSpan.FromSeconds(Resolve(start.ToUnixTimeSeconds(),end.ToUnixTimeSeconds(),inclusive).ShiftSeconds);

    public PvfPassEvent Project(PvfPassEvent pass)
    {
        if(!Inclusive(pass.Event) && !IsSeason(pass.Event))return pass;
        var shift=Shift(pass.SeasonStart,pass.SeasonEnd,Inclusive(pass.Event));
        return pass with {SeasonStart=pass.SeasonStart+shift,SeasonEnd=pass.SeasonEnd+shift};
    }
    internal Cn115SnowSurferActivity Project(Cn115SnowSurferActivity script)
    {
        var shift=Shift(script.Start,script.End,true);
        return script with {Start=script.Start+shift,End=script.End+shift,
            Milestones=script.Milestones.Select(x=>(x.Start+shift,x.End+shift,x.Clears,x.Item,x.Count,x.MailTitle,x.MailText)).ToArray()};
    }
    public PvfBoostUpCapsuleRewards? Project(PvfBoostUpCapsuleRewards? row)
    {
        if(row==null)return null;
        var shift=Shift(row.From,row.Until);
        return row with {From=row.From+shift,Until=row.Until+shift};
    }
    public PvfBoostUpTrainingEnrollmentCatalog Project(PvfBoostUpTrainingEnrollmentCatalog row)
    {
        var shift=Shift(row.Begins,row.Ends,false);
        return row with {Begins=row.Begins+shift,Ends=row.Ends+shift};
    }
    public PvfSpecEventScripts Project(PvfSpecEventScripts rows)
    {
        PvfSpecEventScript Map(PvfSpecEventScript parent)
        {
            if(!Supported(parent.Event) || (InstalledDay == null && RegistryWindow(parent.Event)))return parent;
            var d=Shift(parent.From,parent.Until);
            return parent with { From=parent.From+d,Until=parent.Until+d,
                Specs=parent.Specs.Select(x=>x with {From=x.From+d,Until=x.Until+d}).ToArray() };
        }
        var town=rows.Town;
        if(town?.Event==2833)
        {
            var d=Shift(town.From,town.Until);
            town=town with {From=town.From+d,Until=town.Until+d};
        }
        return rows with {Events=rows.Events.Select(Map).ToArray(),Town=town};
    }
}
