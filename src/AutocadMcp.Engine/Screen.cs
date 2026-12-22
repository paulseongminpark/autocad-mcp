using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace AutocadMcp.Engine;

static class Screen
{
    static readonly string File = Path.Combine(Path.GetDirectoryName(typeof(Screen).Assembly.Location)!, "AutocadMcp.Engine.Ui.dll");
    static readonly bool Built = System.IO.File.Exists(File);
    static readonly bool InAutocad = Path.GetFileNameWithoutExtension(Environment.ProcessPath)?.Equals("acad", StringComparison.OrdinalIgnoreCase) == true;
    static readonly Lazy<HashSet<string>> Declared = new(() => Built ? Read() : []);

    public static Assembly? Module { get; } = InAutocad && Built ? AssemblyLoadContext.GetLoadContext(typeof(Screen).Assembly)!.LoadFromAssemblyPath(File) : null;

    public static bool Holds(string operation) => Declared.Value.Contains(operation);

    static HashSet<string> Read()
    {
        using var file = new PEReader(System.IO.File.OpenRead(File));
        var data = file.GetMetadataReader();
        return [.. data.CustomAttributes.Select(data.GetCustomAttribute).Where(IsOp).Select(Id)];

        bool IsOp(CustomAttribute a) => a.Constructor.Kind == HandleKind.MemberReference
            && data.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent is { Kind: HandleKind.TypeReference } type
            && data.GetString(data.GetTypeReference((TypeReferenceHandle)type).Name) == nameof(OpAttribute);

        string Id(CustomAttribute a)
        {
            var value = data.GetBlobReader(a.Value);
            value.ReadUInt16();
            return value.ReadSerializedString()!;
        }
    }
}
