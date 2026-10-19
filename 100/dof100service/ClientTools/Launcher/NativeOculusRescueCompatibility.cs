// Acceptance selector: leave the original N1770 cell-state call in place.
// This does not install another NPC creator or change any notification body.
internal static class NativeOculusRescueCompatibility
{
    internal const int CellRva=0x25CAD46;
    internal const string CellBytes="E875770000";
    internal static bool NativeRequested(string? value)=>value switch
    {null or "" or "0"=>false,"1"=>true,_=>throw new InvalidDataException("SERVE100_NATIVE_OCULUS_RESCUE must be 0 or 1.")};
    internal static bool ShouldPatch(bool native,int rva)=>!native||rva!=CellRva;
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        if(read(CellRva,5)?.SequenceEqual(Convert.FromHexString(CellBytes))!=true)
            throw new InvalidDataException("Native Oculus rescue requires the original N1770 cell-state call.");
    }
    internal static int SelfTest()
    {
        var site=SceneCompatSites.Values.Single(row=>row.Rva==CellRva);
        if(site.Expected!=CellBytes||site.Stub!=Stubs.OculusRescueCell||site.Target!=0x25D24C0)
            throw new InvalidDataException("Original rescue cell binding differs");
        foreach(string? value in new string?[]{null,"","0","1"})
            if(NativeRequested(value)!=(value=="1"))throw new Exception("Native rescue selector differs");
        foreach(string value in new[]{"true","2"})Reject(()=>NativeRequested(value));
        foreach(bool map in new[]{false,true})
            foreach(bool rescue in new[]{false,true})
                foreach(var row in SceneCompatSites.Values)
                {
                    bool installed=ShouldPatch(rescue,row.Rva)&&NativeOculusMapCompatibility.ShouldPatch(map,row.Rva);
                    bool expected=!(rescue&&row.Rva==CellRva||map&&row.Rva==NativeOculusMapCompatibility.TailRva);
                    if(installed!=expected)throw new Exception("Independent rescue/map selectors changed another compatibility site");
                }
        ValidateOriginal((rva,count)=>rva==CellRva&&count==5?Convert.FromHexString(CellBytes):null);
        Reject(()=>ValidateOriginal((_,_)=>null));
        Reject(()=>ValidateOriginal((_,_)=>new byte[5]));
        Console.WriteLine("PASS Native Oculus rescue selector retains the original cell call, omits only NPC creation compatibility, composes with map selection, and rejects modified bytes; no game process used.");
        return 0;
    }
    private static void Reject(Action action)
    {try{action();}catch(InvalidDataException){return;}throw new Exception("Invalid native rescue profile accepted");}
}
