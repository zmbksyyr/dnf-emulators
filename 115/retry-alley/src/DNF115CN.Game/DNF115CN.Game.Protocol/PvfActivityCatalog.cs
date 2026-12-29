using System;
using System.Collections.Generic;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfActivityCatalog(string Fingerprint, PvfActivityCatalog.Activity[] Activities)
{
	public sealed record Activity(int Id, string Path, string Code, string Region, string Name, string NameSource, string Hint, string Window, string WindowSource, byte Category, long? PeriodStartsAt, long? PeriodEndsAt, string Form);

	public const string RegistryPath = "list/event.lst";

	public const string InformationButtonsPath = "ui/event/informationbuttoninfo.evn";

	public Activity? Find(int id)
	{
		return Array.Find(Activities, (Activity a) => a.Id == id);
	}

	/// <summary>CN runtime accepts only CN/China-routine entries and content shipped in the pinned CN PVF.</summary>
	public static bool IsCnRuntimeRegion(string? region)
	{
		return region is "国服" or "国服常驻" or "内容系统";
	}

	/// <summary>Operational lookup. The full catalog remains available separately for region auditing.</summary>
	public Activity? FindCn(int id)
	{
		Activity? activity = Find(id);
		return activity is not null && IsCnRuntimeRegion(activity.Region) ? activity : null;
	}

	public static PvfActivityCatalog Build(string fingerprint, IReadOnlyList<PvfToken> registry, Func<string, (IReadOnlyList<PvfToken>? Tokens, string Form)> script, Func<string, bool> exists, IReadOnlyList<PvfToken>? informationButtons, Func<int, string, string?> findString)
	{
		return PvfActivityScripts.Build(fingerprint, registry, script, exists, informationButtons, findString);
	}
}
