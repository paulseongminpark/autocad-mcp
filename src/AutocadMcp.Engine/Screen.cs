using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace AutocadMcp.Engine;

static class Screen
{
    const TypeAttributes Static = TypeAttributes.Abstract | TypeAttributes.Sealed;
    static readonly string File = Path.Combine(Path.GetDirectoryName(typeof(Screen).Assembly.Location)!, "AutocadMcp.Engine.Ui.dll");

    public static bool Here { get; } = Path.GetFileNameWithoutExtension(Environment.ProcessPath)?.Equals("acad", StringComparison.OrdinalIgnoreCase) == true;

    public static IEnumerable<Type> Types()
    {
        if (!System.IO.File.Exists(File)) return [];
        var module = AssemblyLoadContext.GetLoadContext(typeof(Screen).Assembly)!.LoadFromAssemblyPath(File);
        using var file = new PEReader(System.IO.File.OpenRead(File));
        var data = file.GetMetadataReader();
        return [.. data.TypeDefinitions.Select(data.GetTypeDefinition)
            .Where(t => (t.Attributes & Static) == Static && t.GetDeclaringType().IsNil)
            .Select(t => module.GetType($"{data.GetString(t.Namespace)}.{data.GetString(t.Name)}".TrimStart('.'), true)!)];
    }
}
