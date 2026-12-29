#nullable enable
using System;
namespace DNF115CN.Game.Protocol;
public static class Cn110LauncherUpdateR38
{
    public sealed record UpdateState(bool BackupTaken,bool ProgramsReplaced,bool RolledBack,bool ConfigPreserved,bool ModsPreserved);
    public static UpdateState Begin()=>new(true,false,false,true,true);
    public static UpdateState Apply(UpdateState s)=>s with{ProgramsReplaced=true};
    public static UpdateState Fail(UpdateState s)=>s with{ProgramsReplaced=false,RolledBack=true};
    public static bool CanStartOffline(bool installed)=>installed;
    public static bool StartServerOnLaunchClick=>true;
    public static (int width,int height) Resize(int w,int h)=> (Math.Max(640,w),Math.Max(480,h));
    public static bool AnnouncementVisible(bool hidden)=>!hidden;
    public static bool CacheReusable(string oldHash,string newHash)=>oldHash==newHash;
    public static bool PopupAnimationEnabled=>true;
    public static bool VersionShownEverywhere(string a,string b,string c)=>a==b&&b==c;
}
