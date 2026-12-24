using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class References
{
    static readonly (string[] Kinds, string[] Properties)[] Known =
    [
        (["AcDbLayerTableRecord"], ["LayerId"]),
        (["AcDbLinetypeTableRecord"], ["LinetypeId", "LinetypeObjectId", "LinetypeObjectIdOverride", "LeaderLineTypeId", "ExtLineType", "ExtLineLinetype", "Dimltype", "Dimltex1", "Dimltex2"]),
        (["AcDbTextStyleTableRecord"], ["TextStyleId", "Dimtxsty"]),
        (["AcDbDimStyleTableRecord"], ["DimensionStyle"]),
        (["AcDbBlockTableRecord"], ["BlockTableRecordId", "BlockId", "BlockContentId", "ArrowSymbolId", "DimBlockId", "Dimblk", "Dimblk1", "Dimblk2", "Dimldrblk"]),
        (["AcDbLayout"], ["Layout", "LayoutId"]),
        (["AcDbMaterial"], ["MaterialId"]),
        (["AcDbVisualStyle"], ["VisualStyleId"]),
        (["AcDbPlaceHolder"], ["PlotStyleNameId"]),
        (["AcDbMlineStyle"], ["Style"]),
        (["AcDbMLeaderStyle"], ["MLeaderStyle"]),
        (["AcDbTableStyle"], ["TableStyle"]),
        (["AcDbBackground"], ["Background"]),
        (["AcDbSection"], ["LiveSection"]),
        (["AcDbRasterImageDefReactor"], ["ReactorId"]),
        (["AcDbEntity"], ["NonRectClipEntityId"]),
        (["AcDbMText", "AcDbFcf", "AcDbBlockReference"], ["Annotation"])
    ];

    static readonly Dictionary<string, string[]> Wanted = Known.SelectMany(k => k.Properties.Select(property => KeyValuePair.Create(property, k.Kinds))).ToDictionary();

    public static string? Refuse(string property, ObjectId now, ObjectId given)
    {
        if (!now.IsNull && given.ObjectClass == now.ObjectClass) return null;
        var wanted = Wanted.GetValueOrDefault(property) ?? (now.IsNull ? [] : [IsDrawn(now) ? "AcDbEntity" : now.ObjectClass.Name]);
        return wanted.Length == 0 || wanted.Any(kind => given.ObjectClass.IsDerivedFrom(RxProperty.Class(kind))) ? null : string.Join(" or ", wanted);
    }

    static bool IsDrawn(ObjectId id) => id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Entity)));
}
