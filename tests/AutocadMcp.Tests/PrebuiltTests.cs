using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public class PrebuiltTests
{
    static readonly string[] Engines = ["AutocadMcp.Engine.dll", "AutocadMcp.Engine.Ui.dll"];
    static readonly Guid SourceLink = new("CC110556-A091-4D38-9FEC-25AB9A351A6A");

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

    [Fact]
    public void Everything_prebuilt_was_built_together_from_the_sources_that_are_here()
    {
        string[] files = [Repository.At("prebuilt", "autocad-mcp.exe"), .. ((string[])["2025", "2027"]).SelectMany(year => Engines.Select(name => Repository.At("prebuilt", year, name)))];
        Assert.SkipUnless(files.All(File.Exists), "prebuilt is not complete");
        var version = Assert.Single(files.Select(file => FileVersionInfo.GetVersionInfo(file).ProductVersion).Distinct());
        Assert.SkipWhen(Git("rev-parse", "--is-shallow-repository") == "true", "a shallow clone does not know the commit prebuilt was built from");
        Assert.Equal("", Git("diff", "--name-only", version!.Split('+')[1], "HEAD", "--", "src", "Directory.Build.props", "Directory.Packages.props", "global.json"));
    }

    [Fact]
    public void Nothing_prebuilt_names_the_folder_it_was_built_in()
    {
        var program = Repository.At("prebuilt", "autocad-mcp.exe");
        string[] engines = [.. ((string[])["2025", "2027"]).SelectMany(year => Engines.Select(name => Repository.At("prebuilt", year, name)))];
        Assert.SkipUnless(engines.Append(program).All(File.Exists), "prebuilt is not complete");
        Assert.Equal(-1, File.ReadAllBytes(program).AsSpan().IndexOf(@"\src\AutocadMcp"u8));
        Assert.All(engines.SelectMany(Sources), source => Assert.StartsWith("/_/src/", source));
    }

    static string Git(params string[] args)
    {
        using var git = Process.Start(new ProcessStartInfo("git", ["-C", Repository.Root, .. args]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var (said, wrong) = (git.StandardOutput.ReadToEnd(), git.StandardError.ReadToEnd());
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, wrong);
        return said.Trim();
    }

    static List<string> Sources(string file)
    {
        using var image = new PEReader(File.OpenRead(file));
        using var symbols = image.ReadEmbeddedPortablePdbDebugDirectoryData(image.ReadDebugDirectory().Single(d => d.Type == DebugDirectoryEntryType.EmbeddedPortablePdb));
        var read = symbols.GetMetadataReader();
        return [.. read.Documents.Select(d => read.GetString(read.GetDocument(d).Name)), .. read.CustomDebugInformation.Select(read.GetCustomDebugInformation).Where(i => read.GetGuid(i.Kind) == SourceLink).Select(i => Encoding.UTF8.GetString(read.GetBlobBytes(i.Value)))];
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
