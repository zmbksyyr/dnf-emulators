// Acceptance selector only: retain the original N1770 tail cookie call.
// The server's existing snapshots and real room loading drive the native map;
// no new call, network read or replacement default-state writer is installed.
internal static class NativeOculusMapCompatibility
{
    internal const int TailRva=0x25CAD76;
    internal const string TailBytes="E82504D203";
    internal static bool NativeRequested(string? value)=>value switch
    {null or "" or "0"=>false,"1"=>true,_=>throw new InvalidDataException("SERVE100_NATIVE_OCULUS_MAP must be 0 or 1.")};
    internal static bool ShouldPatch(bool native,int rva)=>!native||rva!=TailRva;
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        if(read(TailRva,5)?.SequenceEqual(Convert.FromHexString(TailBytes))!=true)
            throw new InvalidDataException("Native Oculus map requires the original N1770 tail cookie call.");
    }
    internal static int SelfTest()
    {
        var site=SceneCompatSites.Values.Single(row=>row.Rva==TailRva);
        if(site.Expected!=TailBytes||site.Stub!=Stubs.OculusRoomDefaults||site.Target!=0x62EB1A0)
            throw new InvalidDataException("Original map tail binding differs");
        foreach(string? value in new string?[]{null,"","0","1"})
            if(NativeRequested(value)!=(value=="1"))throw new Exception("Native map selector differs");
        foreach(string value in new[]{"true","2"})Reject(()=>NativeRequested(value));
        foreach(var row in SceneCompatSites.Values)
            if(ShouldPatch(true,row.Rva)!=(row.Rva!=TailRva)||!ShouldPatch(false,row.Rva))
                throw new Exception("Native map must omit only the default bridge, retaining rescue and other compatibility");
        ValidateOriginal((rva,count)=>rva==TailRva&&count==5?Convert.FromHexString(TailBytes):null);
        Reject(()=>ValidateOriginal((_,_)=>null));
        Reject(()=>ValidateOriginal((_,_)=>new byte[5]));
        Console.WriteLine("PASS Native Oculus map selector omits only the old default bridge, retains the original cookie and rescue bridge, and rejects modified bytes; no game process used.");
        return 0;
    }
    private static void Reject(Action action)
    {try{action();}catch(InvalidDataException){return;}throw new Exception("Invalid native map profile accepted");}
}
