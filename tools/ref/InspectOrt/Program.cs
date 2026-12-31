using System.Reflection;

var asm = Assembly.GetAssembly(typeof(Microsoft.ML.OnnxRuntime.SessionOptions));
var lines = new List<string>();

lines.Add("== types (Ort/Api) ==");
foreach (var t in asm.GetTypes())
{
    if (t.Name.Contains("Ort") || t.Name.Contains("Api"))
        lines.Add($"  {t.FullName}");
}

var apiType = asm.GetType("Microsoft.ML.OnnxRuntime.Api.OrtApi")
             ?? asm.GetTypes().FirstOrDefault(t => t.Name == "OrtApi");
if (apiType != null)
{
    lines.Add("");
    lines.Add($"== OrtApi fields (type: {apiType.FullName}) ==");
    foreach (var f in apiType.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        lines.Add($"  static  {f.Name} : {f.FieldType}");
    foreach (var f in apiType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
    {
        if (f.Name.Contains("Append") || f.Name.Contains("SessionOptions"))
            lines.Add($"  inst    {f.Name} : {f.FieldType}");
    }
    lines.Add("");
    lines.Add("== OrtApi methods ==");
    foreach (var m in apiType.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        lines.Add($"  {m.Name}({string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name))})");
}
else
{
    lines.Add("");
    lines.Add("OrtApi type NOT found; dumping all type names:");
    foreach (var t in asm.GetTypes()) lines.Add("  " + t.FullName);
}

var so = asm.GetType("Microsoft.ML.OnnxRuntime.SessionOptions");
lines.Add("");
lines.Add("== SessionOptions fields ==");
foreach (var f in so.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
    lines.Add($"  {f.Name} : {f.FieldType}");
lines.Add("");
lines.Add("== SessionOptions methods (Append/GetApi/Handle) ==");
foreach (var m in so.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
{
    if (m.Name.Contains("Append") || m.Name.Contains("GetApi") || m.Name.Contains("Handle"))
        lines.Add($"  {m.Name}({string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name))})");
}

File.WriteAllText("ort_internals.txt", string.Join("\n", lines));
Console.WriteLine("written " + lines.Count + " lines");
