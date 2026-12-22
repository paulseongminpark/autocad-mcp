using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public class PrebuiltTests
{
    static readonly string[] Engines = ["AutocadMcp.Engine.dll", "AutocadMcp.Engine.Ui.dll"];

    [Theory]
    [InlineData("2025")]
    [InlineData("2027")]
    public void A_prebuilt_engine_has_the_operations_the_registry_calls_implemented(string year)
    {
        var files = Engines.Select(name => Repository.At("prebuilt", year, name)).ToArray();
        Assert.SkipUnless(files.All(File.Exists), $"prebuilt/{year} has no engine");
        var made = files.SelectMany(Declared).ToHashSet();
        var registry = Operations.Load(Repository.At("config", "operations.json")).All.Where(o => o.Status == "implemented").ToArray();
        Assert.Empty(made.Except(registry.Select(o => o.Id)));
        Assert.Empty(registry.Where(o => o.Tool is null && o.Script is null).Select(o => o.Id).Except(made));
    }

    static List<string> Declared(string file)
    {
        using var image = new PEReader(File.OpenRead(file));
        var types = image.GetMetadataReader();
        return [.. types.CustomAttributes.Select(types.GetCustomAttribute).Where(a => Named(types, a.Constructor) == "OpAttribute").Select(a => First(types.GetBlobReader(a.Value)))];
    }

    static string Named(MetadataReader types, EntityHandle constructor)
    {
        var owner = constructor.Kind == HandleKind.MemberReference
            ? types.GetMemberReference((MemberReferenceHandle)constructor).Parent
            : types.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType();
        return owner.Kind switch
        {
            HandleKind.TypeReference => types.GetString(types.GetTypeReference((TypeReferenceHandle)owner).Name),
            HandleKind.TypeDefinition => types.GetString(types.GetTypeDefinition((TypeDefinitionHandle)owner).Name),
            _ => ""
        };
    }

    static string First(BlobReader value)
    {
        value.ReadUInt16();
        return value.ReadSerializedString()!;
    }
}
