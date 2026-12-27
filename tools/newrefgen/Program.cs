using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
var data = File.ReadAllBytes(args[0]);
using var pe = new PEReader(new MemoryStream(data));
var meta = pe.GetMetadataReader();
System.Console.WriteLine(meta.GetGuid(meta.GetModuleDefinition().Mvid));
int offset = pe.PEHeaders.MetadataStartOffset + meta.GetTableMetadataOffset(TableIndex.TypeDef);
foreach (var type in meta.TypeDefinitions) {
    if ((data[offset] & 7) == 0 && meta.GetString(meta.GetTypeDefinition(type).Name) != "<Module>")
        data[offset] |= 1;
    if ((data[offset] & 7) is 3 or 4 && meta.GetString(meta.GetTypeDefinition(type).Name) is "SinkInfo" or "SourceInfo" or "HitInfo" or "OperationalHitInfo" or "StructuralHitInfo") data[offset] = (byte)((data[offset] & 248) | 2);
    offset += meta.GetTableRowSize(TableIndex.TypeDef);
}
File.WriteAllBytes(args[1], data);
