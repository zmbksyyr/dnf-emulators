internal static class OculusExitCompatibility
{
    internal static bool NativeRequested(string? value)=>value switch
    {null or "" or "0"=>false,"1"=>true,_=>throw new InvalidDataException("SERVE100_NATIVE_OCULUS_EXIT must be 0 or 1.")};
    internal static readonly (int Rva,string Bytes)[] Entries=
    [
        (0x4D3302A,"E871815B01"),
        (0x4D32DE1,"E84AD60000"),
        (0x4D41FC3,"E868E4FFFF")
    ];
    internal static bool ShouldPatch(bool native,int rva)=>!native||!Entries.Any(entry=>entry.Rva==rva);
    internal static void ValidateOriginal(Func<int,int,byte[]?> read)
    {
        foreach(var entry in Entries)
            if(read(entry.Rva,5)?.SequenceEqual(Convert.FromHexString(entry.Bytes))!=true)
                throw new InvalidDataException("Native Oculus exit requires the original return display and input calls.");
    }
    internal static int SelfTest()
    {
        foreach(string? value in new string?[]{null,"","0","1"})
            if(NativeRequested(value)!=(value=="1"))throw new Exception("Native exit selector differs");
        foreach(var entry in Entries)
            if(ShouldPatch(true,entry.Rva)||!ShouldPatch(false,entry.Rva))throw new Exception("Return bridge selection differs");
        if(!ShouldPatch(true,0x33E9385))throw new Exception("Native exit must retain item decoding");
        ValidateOriginal((rva,_)=>Convert.FromHexString(Entries.Single(entry=>entry.Rva==rva).Bytes));
        foreach(string value in new[]{"true","2"})
        {
            bool rejected=false;try{NativeRequested(value);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Invalid native exit selector accepted");
        }
        foreach(bool absent in new[]{false,true})
        {
            bool rejected=false;
            try{ValidateOriginal((_,_)=>absent?null:new byte[5]);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Non-original native exit call accepted");
        }
        Console.WriteLine("PASS Native Oculus exit selector retains fallback bridges and requires three original calls; no game process used.");
        return 0;
    }
}
