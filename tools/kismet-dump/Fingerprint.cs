using System.Globalization;
using System.Text;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.Kismet.Bytecode;
using Votv.Unreal;

// kismet-dump --fingerprint [temp dir]: decodes every Function export in the pak twice, with the mount's KismetReader
// and with UAssetAPI, builds the same canonical text (KismetReader.Canonical) from both and diffs them per function.
// Prints counts; mismatch details go to tools/kismet-dump/out/fingerprint-mismatches.txt (gitignored).
// Reflection is fine here: this is an offline tool, not mount code.
static class Fingerprint
{
    public static void Run(UnrealPak pak, string temp)
    {
        temp = Path.Combine(temp ?? Path.GetTempPath(), "kismet-fp");
        Directory.CreateDirectory(temp);
        var report = new StringBuilder();
        int functions = 0, same = 0, differ = 0, offsetsOnly = 0, oursFailed = 0, theirsFailed = 0, packagesFailed = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var file in pak.Files.Keys.Where(k => k.EndsWith(".uasset") || k.EndsWith(".umap")).Order())
        {
            var stem = file[..file.LastIndexOf('.')];
            var head = new UnrealPackage(pak, stem, headerOnly: true);
            if (!head.Exports.Any(e => e.ClassName == "Function")) continue;
            var pkg = new UnrealPackage(pak, stem);
            var local = Path.Combine(temp, "pkg" + Path.GetExtension(file));
            File.WriteAllBytes(local, pak.Read(file));
            File.WriteAllBytes(Path.ChangeExtension(local, ".uexp"), pak.Read(stem + ".uexp") ?? []);
            UAsset asset = null;
            try { asset = new UAsset(local, UAssetAPI.UnrealTypes.EngineVersion.VER_UE4_27); }
            catch (Exception e) { packagesFailed++; report.AppendLine($"UASSETAPI-PACKAGE {stem}: {e.Message}"); }

            for (var i = 0; i < pkg.Exports.Count; i++)
            {
                if (pkg.Exports[i].ClassName != "Function") continue;
                functions++;
                var name = $"{stem}:{pkg.Exports[i].ObjectName}";
                string ours;
                try { ours = KismetReader.Canonical(KismetReader.ReadFunction(pkg, pkg.Exports[i])); }
                catch (Exception e) { oursFailed++; report.AppendLine($"OURS-FAILED {name}: {e.Message}"); continue; }
                if (asset?.Exports[i] is not FunctionExport fn || fn.ScriptBytecode == null)
                {
                    theirsFailed++;
                    report.AppendLine($"UASSETAPI-FAILED {name}: {(asset == null ? "package" : asset.Exports[i].GetType().Name + " without parsed bytecode")}");
                    continue;
                }
                var theirs = Canonical(fn);
                if (KismetReader.Fingerprint(ours) == KismetReader.Fingerprint(theirs) && ours == theirs) { same++; continue; }
                differ++;
                var a = ours.Split('\n');
                var b = theirs.Split('\n');
                var at = 0;
                while (at < a.Length && at < b.Length && a[at] == b[at]) at++;
                // Same expressions at shifted statement offsets means the two disagree on the size of statement at-1.
                static string Body(string line) => line.Length > 0 && line[0] == '@' ? line[(line.IndexOf(' ') + 1)..] : line;
                var offsetOnly = a.Length == b.Length && a.Zip(b).All(l => Body(l.First) == Body(l.Second));
                if (offsetOnly) offsetsOnly++;
                report.AppendLine($"MISMATCH{(offsetOnly ? " (statement offsets only)" : "")} {name} line {at}\n  before: {(at > 0 ? a[at - 1] : "<start>")}\n  ours:   {(at < a.Length ? a[at] : "<end>")}\n  theirs: {(at < b.Length ? b[at] : "<end>")}");
            }
        }
        Console.WriteLine($"fingerprint: {functions} functions, {same} identical, {differ} differ ({offsetsOnly} in statement offsets only), ours failed {oursFailed}, " +
            $"UAssetAPI failed {theirsFailed} (packages {packagesFailed}), {sw.Elapsed.TotalSeconds:F0}s");
        var outFile = Path.GetFullPath("tools/kismet-dump/out/fingerprint-mismatches.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        File.WriteAllText(outFile, report.ToString());
        Console.WriteLine($"details: {outFile}");
    }

    // Same text as KismetReader.Canonical, built from UAssetAPI's expression objects.
    static string Canonical(FunctionExport fn)
    {
        var sb = new StringBuilder();
        uint offset = 0;
        foreach (var st in fn.ScriptBytecode)
        {
            sb.Append('@').Append(offset).Append(' ');
            Canon(sb, st);
            sb.Append('\n');
            offset += st.GetSize(fn.Asset);
        }
        return sb.ToString();
    }

    static object M(object o, string member)
    {
        var t = o.GetType();
        var f = t.GetField(member);
        if (f != null) return f.GetValue(o);
        var p = t.GetProperty(member);
        if (p != null) return p.GetValue(o);
        throw new MissingMemberException($"{t.Name}.{member}; has: {string.Join(", ", t.GetFields().Select(m => m.Name).Concat(t.GetProperties().Select(m => m.Name)))}");
    }

    static string Prop(object kpp)
    {
        if (kpp == null) return null;
        var path = M(kpp, "New");
        if (path == null) return "old:" + M(M(kpp, "Old"), "Index");
        var names = ((Array)M(path, "Path"))?.Cast<object>().Select(n => n.ToString()).ToArray() ?? [];
        var owner = (int)M(M(path, "ResolvedOwner"), "Index");
        return names.Length == 0 ? "null" : string.Join(".", names) + (owner != 0 ? "@" + owner : "");
    }

    static int Idx(object packageIndex) => packageIndex == null ? 0 : (int)M(packageIndex, "Index");
    static int Bits(object f) => BitConverter.SingleToInt32Bits(Convert.ToSingle(f, CultureInfo.InvariantCulture));

    static void Canon(StringBuilder sb, KismetExpression x)
    {
        string p = null, p2 = null, n = null;
        long i = 0;
        int o = 0;
        string v = null;
        var args = new List<KismetExpression>();
        void Add(object e) { if (e is KismetExpression k) args.Add(k); else if (e is KismetExpression[] ks) args.AddRange(ks); }
        var tok = x.Token.ToString()[3..];
        switch (tok)
        {
            case "LocalVariable": case "InstanceVariable": case "DefaultVariable": case "LocalOutVariable": case "ClassSparseDataVariable":
                p = Prop(M(x, "Variable")); break;
            case "PropertyConst": p = Prop(M(x, "Property")); break;
            case "Return": Add(M(x, "ReturnExpression")); break;
            case "Jump": i = Convert.ToInt64(M(x, "CodeOffset")); break;
            case "JumpIfNot": i = Convert.ToInt64(M(x, "CodeOffset")); Add(M(x, "BooleanExpression")); break;
            case "Skip": i = Convert.ToInt64(M(x, "CodeOffset")); Add(M(x, "SkipExpression")); break;
            case "PushExecutionFlow": i = Convert.ToInt64(M(x, "PushingAddress")); break;
            case "SkipOffsetConst": case "IntConst": case "NothingInt32": case "ByteConst": case "IntConstByte":
                i = Convert.ToInt64(M(x, "Value")); break;
            case "Assert": i = Convert.ToInt64(M(x, "LineNumber")); v = Convert.ToByte(M(x, "DebugMode")).ToString(); Add(M(x, "AssertExpression")); break;
            case "Let": p = Prop(M(x, "Value")); Add(M(x, "Variable")); Add(M(x, "Expression")); break;
            case "LetBool": case "LetObj": case "LetWeakObjPtr": case "LetDelegate": case "LetMulticastDelegate":
                Add(M(x, "VariableExpression")); Add(M(x, "AssignmentExpression")); break;
            case "BitFieldConst": p = Prop(M(x, "Property")); i = Convert.ToInt64(M(x, "Value")); break;
            case "Context": case "Context_FailSilent": case "ClassContext":
                p = Prop(M(x, "RValuePointer")); Add(M(x, "ObjectExpression")); Add(M(x, "ContextExpression")); break;
            case "MetaCast": case "DynamicCast": case "ObjToInterfaceCast": case "CrossInterfaceCast": case "InterfaceToObjCast":
                o = Idx(M(x, "ClassPtr")); Add(M(x, "Target")); break;
            case "VirtualFunction": case "LocalVirtualFunction":
                n = M(x, "VirtualFunctionName").ToString(); Add(M(x, "Parameters")); break;
            case "FinalFunction": case "LocalFinalFunction": case "CallMath":
                o = Idx(M(x, "StackNode")); Add(M(x, "Parameters")); break;
            case "CallMulticastDelegate":
                o = Idx(M(x, "StackNode")); Add(M(x, "Delegate")); Add(M(x, "Parameters")); break;
            case "FloatConst": v = "f=" + Bits(M(x, "Value")); break;
            case "StringConst": case "UnicodeStringConst": n = M(x, "Value").ToString(); break;
            case "ObjectConst": o = Idx(M(x, "Value")); break;
            case "NameConst": n = M(x, "Value").ToString(); break;
            case "InstanceDelegate": n = M(x, "FunctionName").ToString(); break;
            case "VectorConst": { var c = M(x, "Value"); v = $"f={Bits(M(c, "X"))},{Bits(M(c, "Y"))},{Bits(M(c, "Z"))},"; break; }
            case "RotationConst": { var c = M(x, "Value"); v = $"f={Bits(M(c, "Pitch"))},{Bits(M(c, "Yaw"))},{Bits(M(c, "Roll"))},"; break; }
            case "TransformConst":
                {
                    var c = M(x, "Value");
                    var r = M(c, "Rotation"); var t = M(c, "Translation"); var s = M(c, "Scale3D");
                    v = "f=" + string.Concat(new[] { M(r, "X"), M(r, "Y"), M(r, "Z"), M(r, "W"), M(t, "X"), M(t, "Y"), M(t, "Z"), M(s, "X"), M(s, "Y"), M(s, "Z") }.Select(f => Bits(f) + ","));
                    break;
                }
            case "Int64Const": case "UInt64Const": case "DoubleConst": v = "v=" + M(x, "Value"); break;
            case "TextConst":
                {
                    var t = M(x, "Value");
                    i = Convert.ToInt64(M(t, "TextLiteralType"));
                    switch (i)
                    {
                        case 1: Add(M(t, "LocalizedSource")); Add(M(t, "LocalizedKey")); Add(M(t, "LocalizedNamespace")); break;
                        case 2: Add(M(t, "InvariantLiteralString")); break;
                        case 3: Add(M(t, "LiteralString")); break;
                        case 4: o = Idx(M(t, "StringTableAsset")); Add(M(t, "StringTableId")); Add(M(t, "StringTableKey")); break;
                    }
                    break;
                }
            case "StructConst": o = Idx(M(x, "Struct")); i = Convert.ToInt64(M(x, "StructSize")); Add(M(x, "Value")); break;
            case "SetArray": Add(M(x, "AssigningProperty")); Add(M(x, "Elements")); break;
            case "SetSet": Add(M(x, "SetProperty")); Add(M(x, "Elements")); break;
            case "SetMap": Add(M(x, "MapProperty")); Add(M(x, "Elements")); break;
            case "SetConst": case "ArrayConst": p = Prop(M(x, "InnerProperty")); Add(M(x, "Elements")); break;
            case "MapConst": p = Prop(M(x, "KeyProperty")); p2 = Prop(M(x, "ValueProperty")); Add(M(x, "Elements")); break;
            case "PrimitiveCast": i = Convert.ToInt64(M(x, "ConversionType")); Add(M(x, "Target")); break;
            case "StructMemberContext": p = Prop(M(x, "StructMemberExpression")); Add(M(x, "StructExpression")); break;
            case "LetValueOnPersistentFrame": p = Prop(M(x, "DestinationProperty")); Add(M(x, "AssignmentExpression")); break;
            case "BindDelegate": n = M(x, "FunctionName").ToString(); Add(M(x, "Delegate")); Add(M(x, "ObjectTerm")); break;
            case "AddMulticastDelegate": case "RemoveMulticastDelegate": Add(M(x, "Delegate")); Add(M(x, "DelegateToAdd")); break;
            case "ClearMulticastDelegate": Add(M(x, "DelegateToClear")); break;
            case "ArrayGetByRef": Add(M(x, "ArrayVariable")); Add(M(x, "ArrayIndex")); break;
            case "ComputedJump": Add(M(x, "CodeOffsetExpression")); break;
            case "PopExecutionFlowIfNot": Add(M(x, "BooleanExpression")); break;
            case "InterfaceContext": Add(M(x, "InterfaceValue")); break;
            case "SoftObjectConst": case "FieldPathConst": Add(M(x, "Value")); break;
            case "SwitchValue":
                {
                    i = Convert.ToInt64(M(x, "EndGotoOffset"));
                    Add(M(x, "IndexTerm"));
                    var next = new StringBuilder("next=");
                    foreach (var c in (Array)M(x, "Cases"))
                    {
                        Add(M(c, "CaseIndexValueTerm"));
                        Add(M(c, "CaseTerm"));
                        next.Append(M(c, "NextOffset")).Append(',');
                    }
                    Add(M(x, "DefaultTerm"));
                    if (((Array)M(x, "Cases")).Length > 0) v = next.ToString();
                    break;
                }
            case "InstrumentationEvent": i = Convert.ToInt64(M(x, "EventType")); break;
        }
        // Mirror KismetReader.Canon: counts and Context skips are not compared.
        sb.Append(tok).Append('(');
        if (p != null) sb.Append("p=").Append(p).Append(';');
        if (p2 != null) sb.Append("p2=").Append(p2).Append(';');
        if (i != 0 && tok is not ("SetSet" or "SetMap" or "SetConst" or "ArrayConst" or "MapConst")) sb.Append("i=").Append(i).Append(';');
        if (o != 0) sb.Append("o=").Append(o).Append(';');
        if (n != null) sb.Append("n=").Append(n).Append(';');
        if (v != null) sb.Append(v.StartsWith("f=") || v.StartsWith("next=") || v.StartsWith("v=") ? v : "v=" + v).Append(';');
        sb.Append(')');
        if (args.Count == 0) return;
        sb.Append('{');
        foreach (var a in args) { Canon(sb, a); sb.Append(' '); }
        sb.Append('}');
    }
}
