#nullable enable
using System;
using System.Text.Json;
using System.IO;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Server.Api;

public static class GuideFairyPage
{
    public const string Path="/gm/ui/guide";
    public static string PanelJson(int port)
    {
        if(port is <1 or >65535)throw new ArgumentOutOfRangeException(nameof(port));
        return JsonSerializer.Serialize(new{content=new{status=1,tips="打开本地冒险指南",open_type=1,url=$"http://127.0.0.2:{port}{Path}"}});
    }
    // Public landing page only. This is never taken from Host, a query, a character or the saved settings.
    public const string OfficialHelp="https://kf.qq.com/";
    public static string Render(PvfContentSource? source, bool offerPublicHelp=false)
    {
        string rules="[]";
        if(source is not null)
        {
            try { rules=JsonSerializer.Serialize(Cn115GuideFairyRules.Load(source)); }
            catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or PvfFormatException or FormatException or ArgumentException) { }
        }
        using var template=typeof(GuideFairyPage).Assembly.GetManifestResourceStream("GuideFairyPanel.html")
            ?? throw new InvalidDataException("Local help template is missing");
        using var reader=new StreamReader(template);
        var target=offerPublicHelp && source!=null ? OfficialHelp : "";
        return reader.ReadToEnd().Replace("/*HELP_TARGET*/null",JsonSerializer.Serialize(target),StringComparison.Ordinal)
            .Replace("/*RULES_JSON*/[]",rules,StringComparison.Ordinal);
    }
}
