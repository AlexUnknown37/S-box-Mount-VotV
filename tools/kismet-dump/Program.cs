using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.UnrealTypes;
using Votv.Unreal;

var pakPath = Environment.GetEnvironmentVariable("VOTV_PAK") ??
    @"D:\_Games\Voices_of_the_Void\WindowsNoEditor\VotV\Content\Paks\VotV-WindowsNoEditor.pak";
var output = Path.GetFullPath("tools/kismet-dump/out");
Directory.CreateDirectory(output);
using var pak = new UnrealPak(File.OpenRead(pakPath));
if (args.FirstOrDefault() == "--fingerprint") { Fingerprint.Run(pak, args.ElementAtOrDefault(1)); return; }
var provider = new DefaultFileProvider(Path.GetDirectoryName(pakPath)!, SearchOption.TopDirectoryOnly,
    new VersionContainer(EGame.GAME_UE4_27));
provider.RegisterVfs(Path.GetFullPath(pakPath));
provider.Mount();

var paths = pak.Files.Keys.Where(path => (path.EndsWith(".uasset") || path.EndsWith(".umap")) &&
    (args.Length != 0 ? args.Any(s => path.Contains(s, StringComparison.OrdinalIgnoreCase)) :
    path.Contains("/objects/caves2/") || path.Contains("subAreaTransition", StringComparison.OrdinalIgnoreCase) ||
    path.Contains("antibreatherSPawner", StringComparison.OrdinalIgnoreCase) ||
    path.Contains("/objects/prop_radCrystal", StringComparison.OrdinalIgnoreCase) ||
    path.EndsWith("/prop_lifeCrystal.uasset", StringComparison.OrdinalIgnoreCase) ||
    path.EndsWith("/prop_coalVein.uasset", StringComparison.OrdinalIgnoreCase) ||
    path.EndsWith("/prop_ironVein.uasset", StringComparison.OrdinalIgnoreCase) ||
    path.EndsWith("/stalagSpawner.uasset", StringComparison.OrdinalIgnoreCase) ||
    path.EndsWith("/list_props.uasset") || path.EndsWith("/meshes/coalvein/coalvein.uasset") ||
    path.EndsWith("/meshes/coalvein/ironvein.uasset") ||
    path.EndsWith("/main/lib.uasset") || path.EndsWith("/main/lib_obj.uasset") ||
    path.EndsWith("/main/mainGamemode.uasset") || path.EndsWith("/main/saveSlot.uasset") ||
    path.Contains("/meshes/caves/") || path.EndsWith("/sl_caves.umap") || path.EndsWith("/untitled_1.umap")));
foreach (var path in paths)
{
    var name = Path.GetFileNameWithoutExtension(path);
    var stem = path[..path.LastIndexOf('.')];
    var key = stem.Replace("votv/content/", "", StringComparison.OrdinalIgnoreCase).Replace('/', '~');
    Console.WriteLine(path);
    if (name is "untitled_1" or "sl_caves")
    {
        var map = new UnrealPackage(pak, stem);
        var exports = map.Exports.Select((e, i) => (e, i)).Where(row =>
            System.Text.RegularExpressions.Regex.IsMatch(row.e.ClassName + " " + row.e.ObjectName,
                "cave|subareatransition|levelstreaming|playerstart|^mainPlayer_C mainPlayer|^world |^level PersistentLevel", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        var ids = exports.Select(row => row.i + 1).ToHashSet();
        exports.AddRange(map.Exports.Select((e, i) => (e, i)).Where(row => ids.Contains(row.e.OuterIndex) && !ids.Contains(row.i + 1)));
        var related = new HashSet<int>(exports.Select(row => row.i + 1));
        for (var j = 0; j < exports.Count; j++)
        {
            var (item, _) = exports[j];
            try
            {
                var props = PropertyReader.ReadTagged(map, map.ExportReader(item));
                foreach (var keyName in new[] { "AttachParent", "RootComponent" })
                    if (props.Get<ObjectRef>(keyName).Index is var index && index > 0 && related.Add(index))
                        exports.Add((map.Exports[index - 1], index - 1));
            }
            catch (Exception) { }
        }
        File.WriteAllLines(Path.Combine(output, key + ".inventory.txt"),
            map.Exports.Select((e, i) => $"{i + 1} {e.ClassName} {e.ObjectName} outer={e.OuterIndex}")
                .Concat(map.Imports.Select((e, i) => $"{-i-1} {e.ClassName} {e.ObjectName} outer={e.OuterIndex}")));
        var rows = new List<object>();
        foreach (var (e, i) in exports.OrderBy(row => row.i))
        {
            try
            {
                rows.Add(new { Index = i + 1, e.ClassName, e.ObjectName, e.OuterIndex,
                    Properties = PropertyReader.ReadTagged(map, map.ExportReader(e)) });
            }
            catch (Exception failure) { rows.Add(new { Index = i + 1, e.ObjectName, Error = failure.Message }); }
        }
        File.WriteAllText(Path.Combine(output, key + ".placements.json"), JsonConvert.SerializeObject(rows, Formatting.Indented));
        if (name == "untitled_1") continue;
    }
    if (path.Contains("/meshes/"))
    {
        try
        {
            var meshPackage = new UnrealPackage(pak, stem);
            if (meshPackage.FindExport("StaticMesh") is null) continue;
            var mesh = StaticMeshReader.Read(meshPackage);
            var bounds = Enumerable.Range(0, 3).Select(axis =>
            {
                var coordinates = mesh.Positions.Where((v, i) => i % 3 == axis).ToArray();
                return new[] { coordinates.Min(), coordinates.Max() };
            }).ToArray();
            Console.WriteLine("  bounds " + JsonConvert.SerializeObject(bounds));
        }
        catch (Exception e) { Console.WriteLine("  mesh: " + e.Message); }
    }
    try
    {
        var objects = name is "lib" or "lib_obj" or "mainGamemode" or "saveSlot" ? [] : provider.LoadPackage(path).GetExports();
        File.WriteAllText(Path.Combine(output, key + ".json"), JsonConvert.SerializeObject(objects, Formatting.Indented));
    }
    catch (Exception e) { Console.WriteLine("  CUE4Parse: " + e.Message); }

    if (path.Contains("/meshes/")) continue;
    try
    {
        var input = Path.Combine(output, "raw");
        Directory.CreateDirectory(input);
        var assetPath = Path.Combine(input, key + ".uasset");
        File.WriteAllBytes(assetPath, pak.Read(path));
        var exp = pak.Read(stem + ".uexp");
        if (exp != null) File.WriteAllBytes(Path.ChangeExtension(assetPath, ".uexp"), exp);
        var asset = new UAsset(assetPath, EngineVersion.VER_UE4_27);
        if (name is "lib" or "lib_obj" or "mainGamemode" or "saveSlot")
        {
            foreach (var function in asset.Exports.OfType<FunctionExport>())
                if (!System.Text.RegularExpressions.Regex.IsMatch(function.ObjectName.ToString(),
                    "Sub Area|subArea|obj_static|cave|Level|transition|spawn|start|ExecuteUbergraph|load|ReceiveBeginPlay|transformToPlayer|saveObjects|saveToSlot|playerPositionToTransform|^save$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    function.ScriptBytecode = null;
        }
        File.WriteAllText(Path.Combine(output, key + ".uasset.json"), asset.SerializeJson(Formatting.Indented));
        var offsets = new Dictionary<string, List<uint>>();
        foreach (var function in asset.Exports.OfType<FunctionExport>())
        {
            if (function.ScriptBytecode == null) continue;
            uint offset = 0;
            var entries = new List<uint>();
            foreach (var instruction in function.ScriptBytecode)
            {
                entries.Add(offset);
                offset += instruction.GetSize(asset);
            }
            if (offset != function.ScriptBytecodeSize)
                Console.WriteLine($"  Bytecode size differs for {function.ObjectName}: {offset} vs {function.ScriptBytecodeSize}");
            offsets.Add(function.ObjectName.ToString(), entries);
        }
        File.WriteAllText(Path.Combine(output, key + ".offsets.json"), JsonConvert.SerializeObject(offsets));
    }
    catch (Exception e) { Console.WriteLine("  UAssetAPI: " + e.Message); }
}
