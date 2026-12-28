using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace AutocadMcp.Tests;

sealed class Assemblies(IEnumerable<string> files) : IDisposable
{
    readonly Dictionary<string, Declared> all = files.ToDictionary(file => Path.GetFileNameWithoutExtension(file), file => new Declared(file), StringComparer.OrdinalIgnoreCase);

    readonly record struct Use(string Assembly, string Type, string? Member);

    public IEnumerable<string> Lacking(string program, out IReadOnlyCollection<string> elsewhere)
    {
        using var image = new PEReader(File.OpenRead(program));
        var read = image.GetMetadataReader();
        var used = read.TypeReferences.Select(type => new Use(Home(read, type), Signatures.Of(read, type), null)).Concat(read.MemberReferences.Select(read.GetMemberReference)
            .Where(member => member.Parent.Kind is HandleKind.TypeReference).Select(member => new Use(Home(read, (TypeReferenceHandle)member.Parent), Signatures.Of(read, member.Parent), Signatures.Of(read, member)))).Where(u => u.Assembly != "").ToArray();
        elsewhere = used.Select(u => u.Assembly).Where(name => !all.ContainsKey(name)).ToHashSet();
        return [.. used.Where(u => all.TryGetValue(u.Assembly, out var there) && !there.Has(u.Type, u.Member, this)).Select(u => $"{u.Assembly}: {u.Type} {u.Member}")];
    }

    static string Home(MetadataReader read, TypeReferenceHandle type) => read.GetTypeReference(type).ResolutionScope switch
    {
        { Kind: HandleKind.AssemblyReference } assembly => read.GetString(read.GetAssemblyReference((AssemblyReferenceHandle)assembly).Name),
        { Kind: HandleKind.TypeReference } outer => Home(read, (TypeReferenceHandle)outer),
        _ => ""
    };

    public void Dispose() { foreach (var one in all.Values) one.Dispose(); }

    sealed class Declared(string file) : IDisposable
    {
        readonly PEReader image = new(File.OpenRead(file));
        Dictionary<string, (HashSet<string> Members, string? Base, string Home)>? types;

        public bool Has(string type, string? member, Assemblies all)
        {
            var read = image.GetMetadataReader();
            types ??= read.TypeDefinitions.ToDictionary(h => Signatures.Of(read, h), h => Of(read, read.GetTypeDefinition(h)));
            if (!types.TryGetValue(type, out var found))
                return read.ExportedTypes.Select(read.GetExportedType).Any(e => $"{read.GetString(e.Namespace)}.{read.GetString(e.Name)}" == type
                    && all.all.TryGetValue(read.GetString(read.GetAssemblyReference((AssemblyReferenceHandle)e.Implementation).Name), out var moved) && moved.Has(type, member, all));
            return member is null || found.Members.Contains(member) || found.Base is { } above && all.all.TryGetValue(found.Home, out var there) && there.Has(above, member, all);
        }

        (HashSet<string>, string?, string) Of(MetadataReader read, TypeDefinition type) =>
        ([
            .. type.GetMethods().Select(read.GetMethodDefinition).Select(m => $"{read.GetString(m.Name)} {Signatures.Of(m.DecodeSignature(Signatures.One, null))}"),
            .. type.GetFields().Select(read.GetFieldDefinition).Select(f => $"{read.GetString(f.Name)} {f.DecodeSignature(Signatures.One, null)}")
        ],
            type.BaseType.IsNil || type.BaseType.Kind is HandleKind.TypeSpecification ? null : Signatures.Of(read, type.BaseType),
            type.BaseType.Kind is HandleKind.TypeReference && !type.BaseType.IsNil ? Home(read, (TypeReferenceHandle)type.BaseType) : Path.GetFileNameWithoutExtension(file));

        public void Dispose() => image.Dispose();
    }

    sealed class Signatures : ISignatureTypeProvider<string, object?>
    {
        public static readonly Signatures One = new();

        public static string Of(MethodSignature<string> made) => $"{made.ReturnType} ({string.Join(", ", made.ParameterTypes)}) {made.GenericParameterCount} {made.Header.IsInstance}";

        public static string Of(MetadataReader read, MemberReference member) => $"{read.GetString(member.Name)} {(member.GetKind() is MemberReferenceKind.Field ? member.DecodeFieldSignature(One, null) : Of(member.DecodeMethodSignature(One, null)))}";

        public static string Of(MetadataReader read, EntityHandle type)
        {
            var (space, name, outer) = type.Kind is HandleKind.TypeDefinition
                ? read.GetTypeDefinition((TypeDefinitionHandle)type) is var made ? (made.Namespace, made.Name, (EntityHandle)made.GetDeclaringType()) : default
                : read.GetTypeReference((TypeReferenceHandle)type) is var used ? (used.Namespace, used.Name, used.ResolutionScope.Kind is HandleKind.TypeReference ? used.ResolutionScope : default) : default;
            return outer.IsNil ? $"{read.GetString(space)}.{read.GetString(name)}" : $"{Of(read, outer)}/{read.GetString(name)}";
        }

        public string GetPrimitiveType(PrimitiveTypeCode code) => $"{code}";
        public string GetTypeFromDefinition(MetadataReader read, TypeDefinitionHandle type, byte kind) => Of(read, type);
        public string GetTypeFromReference(MetadataReader read, TypeReferenceHandle type, byte kind) => Of(read, type);
        public string GetTypeFromSpecification(MetadataReader read, object? context, TypeSpecificationHandle type, byte kind) => read.GetTypeSpecification(type).DecodeSignature(this, context);
        public string GetSZArrayType(string element) => $"{element}[]";
        public string GetArrayType(string element, ArrayShape shape) => $"{element}[{shape.Rank}]";
        public string GetByReferenceType(string element) => $"{element}&";
        public string GetPointerType(string element) => $"{element}*";
        public string GetPinnedType(string element) => element;
        public string GetModifiedType(string modifier, string element, bool isRequired) => $"{element} {modifier}";
        public string GetGenericInstantiation(string type, ImmutableArray<string> arguments) => $"{type}<{string.Join(", ", arguments)}>";
        public string GetGenericMethodParameter(object? context, int index) => $"!!{index}";
        public string GetGenericTypeParameter(object? context, int index) => $"!{index}";
        public string GetFunctionPointerType(MethodSignature<string> signature) => $"*{Of(signature)}";
    }
}
