#:property PublishAot=false
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

var folder = Directory.CreateDirectory(args[0]).FullName;
foreach (var library in args[1..])
{
    var bytes = File.ReadAllBytes(library);
    using var image = new PEReader(new MemoryStream(bytes));
    var types = image.GetMetadataReader();
    var table = image.PEHeaders.MetadataStartOffset + types.GetTableMetadataOffset(TableIndex.AssemblyRef);
    foreach (var (row, reference) in types.AssemblyReferences.Index())
        if (types.GetAssemblyReference(reference).Version is { Major: > 8, Minor: 0, Build: 0, Revision: 0 })
            BitConverter.TryWriteBytes(bytes.AsSpan(table + row * types.GetTableRowSize(TableIndex.AssemblyRef)), (ushort)8);
    File.WriteAllBytes(Path.Combine(folder, Path.GetFileName(library)), bytes);
}
