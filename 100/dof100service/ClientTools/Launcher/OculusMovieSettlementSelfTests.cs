internal static class OculusMovieSettlementSelfTests
{
    internal static int Run()
    {
        int count=0;
        void Check(bool value){if(!value)throw new InvalidDataException("Oculus movie settlement contract failed");count++;}
        try
        {
            foreach(string? value in new string?[]{null,"","0","1"})
                Check(OculusMovieSettlementCompatibility.NativeRequested(value)==(value=="1"));
            foreach(string invalid in new[]{"true","01","2"})
            {
                bool rejected=false;
                try{OculusMovieSettlementCompatibility.NativeRequested(invalid);}catch(InvalidDataException){rejected=true;}
                Check(rejected);
            }
            foreach(bool native in new[]{false,true})foreach(bool patched in new[]{false,true})foreach(bool verified in new[]{false,true})
                Check(OculusMovieSettlementCompatibility.Ready(native,patched,verified)==(native?verified&&!patched:patched));
            var entries=OculusMovieSettlementCompatibility.Entries;
            byte[][] originals=entries.Select(e=>Convert.FromHexString(e.Bytes)).ToArray();
            OculusMovieSettlementCompatibility.Validate((rva,_)=>originals[Array.FindIndex(entries,e=>e.Rva==rva)]);
            for(int index=0;index<entries.Length;index++)
                for(int at=0;at<originals[index].Length;at++)
                {
                    byte[] changed=originals[index].ToArray();changed[at]^=1;bool rejected=false;
                    try{OculusMovieSettlementCompatibility.Validate((rva,_)=>rva==entries[index].Rva?changed:originals[Array.FindIndex(entries,e=>e.Rva==rva)]);}
                    catch(InvalidDataException){rejected=true;}
                    Check(rejected);
                }
            byte[][] patches=originals.Select(b=>Enumerable.Repeat((byte)0x90,b.Length).ToArray()).ToArray();
            foreach(byte[] patch in patches)patch[0]=0xE9;
            for(int failure=-1;failure<4;failure++)
            {
                byte[][] memory=originals.Select(b=>b.ToArray()).ToArray();int writes=0,reads=0;bool failed=false,triggered=false;
                try
                {
                    OculusMovieSettlementCompatibility.Apply(patches,(index,b)=>
                    {
                        memory[index]=b.ToArray();
                        if(writes++==failure&&!triggered){triggered=true;throw new IOException("Injected write/protection failure");}
                    },index=>
                    {
                        byte[] b=memory[index];
                        if(failure>=2&&reads++==failure&&!triggered){triggered=true;return new byte[b.Length];}
                        return b;
                    });
                }
                catch(IOException){failed=true;}
                Check(failed==(failure>=0));
                for(int i=0;i<entries.Length;i++)Check(memory[i].SequenceEqual(failed?originals[i]:patches[i]));
            }
            bool unsafeRollback=false;int writeCount=0;
            try{OculusMovieSettlementCompatibility.Apply(patches,(_,_)=>{writeCount++;throw new IOException("Permanent write failure");},i=>originals[i]);}
            catch(VideoAbsolutePathRollbackException){unsafeRollback=true;}
            Check(unsafeRollback&&writeCount==3);
            foreach(var (address,active) in new (int,bool)[]{(0x33D9D0F,false),(0x33D9D10,true),(0x33DA2D0,true),(0x33DA2D1,false),(0x2B55BA0,true),(0x2B55C2F,true),(0x2B55C30,false)})
            {
                byte[] stack=BitConverter.GetBytes(0x140000000L+address);
                Check(OculusMovieSettlementCompatibility.HasActiveFrame(0x140000000,0x140000000L+address,[])==active);
                Check(OculusMovieSettlementCompatibility.HasActiveFrame(0x140000000,0,stack)==active);
            }
            Console.WriteLine($"Oculus movie settlement: {count}/{count} PASS; client UI NOT_OBSERVED");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
