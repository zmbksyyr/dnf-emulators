/// <summary>场景兼容补丁布局（<see cref="SceneCompatSites"/>）的自检用例。</summary>
internal static class SceneCompatLayoutSelfTests
{
    internal static int Run()
    {
        try
        {
            var sites=SceneCompatSites.Values;
            SceneCompatLayout.Validate(sites);
            if(SceneCompatLayout.ActorRaw8Offset!=0x8000||SceneCompatLayout.Experience32Offset!=0x8600
                ||sites[64].Stub!=Stubs.ActorPanelRaw8||sites[67].Stub!=Stubs.Experience32
                ||sites[64].Target!=0x5078CC0||sites[67].Target!=0x5078CA0)
                throw new InvalidDataException("Actual generated scene registry differs from paired experience anchors");
            int passed=1;
            foreach(string fault in new[]{"reordered","missing","oversize","capacity","duplicate","restored-native-patch","foreign-empty"})
            {
                var bad=sites.ToList();
                switch(fault)
                {
                    case "reordered": (bad[64],bad[65])=(bad[65],bad[64]);break;
                    case "missing": bad.RemoveAt(67);break;
                    case "oversize": bad[0]=(bad[0].Rva,bad[0].Expected,new string('0',2*(SceneCompatLayout.SlotBytes+1)),bad[0].Target);break;
                    case "capacity": while(bad.Count<=SceneCompatLayout.AllocationBytes/SceneCompatLayout.SlotBytes)bad.Add((bad.Count,"E800000000","C3",0));break;
                    case "duplicate": bad.Add(bad[0]);break;
                    case "restored-native-patch":
                        int native=bad.FindIndex(site=>site.Rva==0x25CAD46);
                        bad[native]=(bad[native].Rva,bad[native].Expected,"C3",bad[native].Target);break;
                    case "foreign-empty": bad[0]=(bad[0].Rva,bad[0].Expected,"",bad[0].Target);break;
                }
                bool rejected=false;
                try{SceneCompatLayout.Validate(bad);}catch(InvalidDataException){rejected=true;}
                if(!rejected)throw new InvalidDataException("Scene layout accepted "+fault);
                passed++;
            }
            Console.WriteLine($"SCENE_LAYOUT_SELF_TEST_OK {passed}/{passed}");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
