using System.Buffers.Binary;

internal static class EquipmentGuideSelfTests
{
    internal static int Run()
    {
        int count=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidDataException("Equipment guide self-test: "+name);
            count++;
        }
        try
        {
            var signatures=EquipmentGuideCompatibility.Signatures.ToDictionary(s=>s.Rva,s=>Convert.FromHexString(s.Bytes));
            EquipmentGuideCompatibility.Validate((rva,size)=>signatures[rva]);
            foreach(var entry in signatures)
            {
                byte[] corrupt=entry.Value.ToArray();corrupt[^1]^=1;
                bool refused=false;
                try{EquipmentGuideCompatibility.Validate((rva,size)=>rva==entry.Key?corrupt:signatures[rva]);}
                catch(InvalidDataException){refused=true;}
                Check(refused,"mismatched caller, globals or native consumer refused");
            }
            foreach(byte[]? missing in new byte[]?[]{null,[],[0xE8]})
            {
                bool refused=false;
                try{EquipmentGuideCompatibility.Validate((rva,size)=>missing);}
                catch(InvalidDataException){refused=true;}
                Check(refused,"missing or truncated instruction refused");
            }
            byte[] original=Convert.FromHexString("E8A04EF103"),patch=[0xE8,1,2,3,4];
            Check(EquipmentGuideCompatibility.Site==0xFF620B
                &&EquipmentGuideCompatibility.Site+5+BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(1))==0x4F0B0B0,
                "complete equipment-guide native CALL");
            const long image=0x140000000;
            foreach(var (start,end) in new(int,int)[]{(0xFF6140,0xFF6347),(0x4F0B0B0,0x4F0B0FD)})
                foreach(var (address,active) in new(int,bool)[]{(start-1,false),(start,true),(end-1,true),(end,false)})
                {
                    byte[] stack=new byte[16];BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8),image+address);
                    Check(EquipmentGuideCompatibility.HasActiveFrame(image,image+address,[])==active
                        &&EquipmentGuideCompatibility.HasActiveFrame(image,image,stack)==active,"instruction/return frame boundary");
                }
            byte[] memory=original.ToArray();
            EquipmentGuideCompatibility.ApplyPatch(patch,b=>memory=b.ToArray(),()=>memory);
            Check(memory.SequenceEqual(patch),"verified installation");
            int attempts=0;bool initialRejected=false;
            try{EquipmentGuideCompatibility.ApplyPatch(patch,_=>attempts++,()=>memory);}
            catch(InvalidDataException){initialRejected=true;}
            Check(initialRejected&&attempts==0,"already modified call never overwritten");
            foreach(bool readbackFailure in new[]{false,true})
            {
                memory=original.ToArray();int writes=0,reads=0;Exception? failure=null;
                var partial=new IOException("partial write");
                try
                {
                    EquipmentGuideCompatibility.ApplyPatch(patch,b=>{
                        writes++;
                        if(writes==1&&!readbackFailure){b.AsSpan(0,2).CopyTo(memory);throw partial;}
                        memory=b.ToArray();
                    },()=>++reads==2&&readbackFailure?new byte[5]:memory);
                }
                catch(Exception error){failure=error;}
                Check(failure is IOException&&writes==2&&memory.SequenceEqual(original)
                    &&(readbackFailure||ReferenceEquals(failure,partial)),"partial write/readback failure restores original");
            }
            memory=original.ToArray();attempts=0;Exception? aggregate=null;
            try
            {
                EquipmentGuideCompatibility.ApplyPatch(patch,b=>{
                    attempts++;b.AsSpan(0,2).CopyTo(memory);throw new IOException("write failure");
                },()=>memory);
            }
            catch(Exception error){aggregate=error;}
            Check(aggregate is EquipmentGuideRollbackException&&attempts==2,"unverified rollback remains fatal");
            Console.WriteLine($"Equipment guide self-test: {count}/{count}; signatures, active frames and rollback; UI NOT_OBSERVED");
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
