// Gives Archipelago.MultiClient.Net an assembly name of our own. Rerun it when updating the library:
//   copy <game>/Wildfrost_Data/Managed/Mono.Cecil.dll into an empty folder, then
//   mcs -r:<folder>/Mono.Cecil.dll -out:<folder>/rename.exe tools/RenameClientLib.cs
//   mono <folder>/rename.exe <NuGet net45 dll> "Wildfrost Archipelago/lib/WildfrostZoomlin.MultiClient.Net.dll"
// Why: the game loads the DLLs of every installed mod, on or off, and matches references by name only, so with
// another mod shipping an older copy ours ran against that one and connecting hung (found 2026-12-31).
using System.IO;
using Mono.Cecil;

static class RenameClientLib
{
    static void Main(string[] args)
    {
        string name = Path.GetFileNameWithoutExtension(args[1]);
        var assembly = AssemblyDefinition.ReadAssembly(args[0]);
        assembly.Name.Name = name;
        assembly.MainModule.Name = name + ".dll";
        assembly.Write(args[1]);
    }
}
