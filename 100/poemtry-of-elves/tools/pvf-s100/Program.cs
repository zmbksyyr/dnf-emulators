using System;
using System.IO;
using Serve100.GameWorld.NativePvf100;

// pvf-s100: list/extract files from a PVF using S100's own native reader.
// The reader takes the keys from the DNF.exe next to the PVF (matched set:
// DNF.exe + Script.pvf + sk.dat), so no EXE fingerprint or external key file.
// usage:
//   pvf-s100 <Script.pvf> list <substring>
//   pvf-s100 <Script.pvf> extract <relativePath> <outputFile>
class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("usage: pvf-s100 <Script.pvf> list <substring>");
            Console.WriteLine("       pvf-s100 <Script.pvf> extract <relativePath> <outputFile>");
            return 2;
        }
        string pvfPath = args[0];
        string mode = args[1];
        try
        {
            using PvfArchive archive = PvfArchive.Open(pvfPath);
            Console.WriteLine($"fileCount={archive.FileCount} format={archive.Format}");
            if (mode == "check-blade" && args[2]=="v34-file")
            {
                foreach (var edit in BladeV34.Build(archive))
                    Console.WriteLine($"{archive.GetPath(edit.Key)} bytes={edit.Value.Length}");
                return 0;
            }
            if (mode == "list")
            {
                string sub = args[2];
                int n = 0;
                for (int i = 0; i < archive.FileCount; i++)
                {
                    string p = archive.GetPath(i);
                    if (p.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Console.WriteLine(p);
                        n++;
                    }
                }
                Console.WriteLine($"matches={n}");
                return 0;
            }
            if (mode == "extract")
            {
                if (args.Length < 4) { Console.WriteLine("extract needs <relativePath> <outputFile>"); return 2; }
                string rel = args[2];
                string outFile = args[3];
                int idx = archive.Find(rel);
                Console.WriteLine($"fileIndex={idx}");
                if (idx < 0) { Console.WriteLine($"NOT FOUND: {rel}"); return 1; }
                string content = archive.ReadText(idx);
                File.WriteAllText(outFile, content);
                Console.WriteLine($"OK wrote {content.Length} chars to {outFile}");
                return 0;
            }
            Console.WriteLine("unknown mode: " + mode);
            return 2;
        }
        catch (Exception ex)
        {
            Console.WriteLine("ERROR: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }
}
