internal static class PartyVitalsSelfTests
{
    internal static int Run()
    {
        int count=0;
        void Check(bool value){if(!value)throw new InvalidDataException("Party vitals installation contract failed");count++;}
        try
        {
            foreach(var value in new string?[]{null,"","0","1"})Check(PartyVitalsCompatibility.NativeRequested(value)==(value=="1"));
            foreach(var value in new[]{"true"," 1","2"})
            {bool rejected=false;try{PartyVitalsCompatibility.NativeRequested(value);}catch(InvalidDataException){rejected=true;}Check(rejected);}
            foreach(bool native in new[]{false,true})foreach(bool patched in new[]{false,true})foreach(bool verified in new[]{false,true})
                Check(PartyVitalsCompatibility.Ready(native,patched,verified)==(native?verified&&!patched:patched));
            var anchors=PartyVitalsCompatibility.Anchors;
            byte[]? Read(int rva,int size)=>Convert.FromHexString(anchors.Single(e=>e.Rva==rva).Bytes);
            PartyVitalsCompatibility.Validate(Read);
            foreach(var anchor in anchors)
                for(int index=0;index<anchor.Bytes.Length/2;index++)
                {
                    byte[] changed=Convert.FromHexString(anchor.Bytes);changed[index]^=1;bool rejected=false;
                    try{PartyVitalsCompatibility.Validate((rva,size)=>rva==anchor.Rva?changed:Read(rva,size));}
                    catch(InvalidDataException){rejected=true;}
                    Check(rejected);
                }
            byte[] original=Convert.FromHexString(PartyVitalsCompatibility.Original),patch=Enumerable.Repeat((byte)0x90,original.Length).ToArray();patch[0]=0xE9;
            for(int failure=-1;failure<3;failure++)
            {
                byte[] memory=original.ToArray();int writes=0,reads=0;bool failed=false;
                try
                {
                    PartyVitalsCompatibility.Apply(patch,b=>{memory=b.ToArray();if(writes++==0&&failure==0)throw new IOException("Injected protection/write failure");},
                        ()=>++reads==2&&failure==1?new byte[memory.Length]:memory);
                }
                catch(IOException){failed=true;}
                Check(failed==(failure is 0 or 1));Check(memory.SequenceEqual(failed?original:patch));
            }
            bool unsafeRollback=false;
            try{PartyVitalsCompatibility.Apply(patch,_=>throw new IOException("Permanent write failure"),()=>original);}
            catch(PartyVitalsRollbackException){unsafeRollback=true;}
            Check(unsafeRollback);
            foreach(var (rva,active) in new (int,bool)[]{(0x3680B5F,false),(0x3680B60,true),(0x3681778,true),(0x3681779,false)})
            {
                long address=0x180000000L+rva;
                Check(PartyVitalsCompatibility.HasActiveFrame(0x180000000,address,[])==active);
                Check(PartyVitalsCompatibility.HasActiveFrame(0x180000000,0,BitConverter.GetBytes(address))==active);
            }
            Console.WriteLine($"Party vitals installation: {count}/{count} PASS; client UI NOT_OBSERVED");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
