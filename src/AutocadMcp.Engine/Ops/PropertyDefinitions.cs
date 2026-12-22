using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static unsafe class PropertyDefinitions
{
    const string Core = "acdb26.dll";
    const string Text = "AutocadMcp property", PaletteText = "AutocadMcp OPM property", Category = "AutocadMcp", Path = "Owner/Name", ComName = "AutocadMcpComProp";
    const int Weight = 100, Distance = 1, TwoPointers = 16;

    [Op("extend.property.define", "Attach a description to a temporary class and read it back")]
    static object Define(Job job, string text = Text) => Describe("extend.property.define", text);

    [Op("extend.property.describe", "Attach a description to a temporary class and read it back")]
    static object Describe(Job job, string text = Text) => Describe("extend.property.describe", text);

    [Op("extend.property.define_collection", "Attach a collection property description to a temporary class and read it back")]
    static object Collection(Job job) => Describe("extend.property.define_collection", Text);

    [Op("extend.property.define_dictionary", "Attach a dictionary property description to a temporary class and read it back")]
    static object Dictionary(Job job) => Describe("extend.property.define_dictionary", Text);

    [Op("extend.property.define_indexed", "Attach an indexed property description to a temporary class and read it back")]
    static object Indexed(Job job) => Describe("extend.property.define_indexed", Text);

    [Op("extend.property.overrule", "Attach an overruled property description to a temporary class and read it back")]
    static object Overrule(Job job) => Describe("extend.property.overrule", Text);

    [Op("extend.opm.define_property", "Attach a palette property description to a temporary class and read it back")]
    static object Palette(Job job, string description = PaletteText) => Describe("extend.opm.define_property", description);

    [Op("extend.opm.define_property2", "Attach a palette property description to a temporary class and read it back")]
    static object Palette2(Job job, string description = PaletteText) => Describe("extend.opm.define_property2", description);

    [Op("extend.opm.enum_property", "Attach an enumerated property description to a temporary class and read it back")]
    static object Enumerated(Job job, string description = PaletteText) => Describe("extend.opm.enum_property", description);

    [Op("extend.property.category", "Attach a palette category to a temporary class and read it back")]
    static object Place(Job job, string category = Category) => Attach("extend.property.category", "AcRxUiPlacementAttribute", at => placement(at, category, Weight));

    [Op("extend.opm.map_category", "Attach a palette category to a temporary class and read it back")]
    static object MapCategory(Job job, string category = Category) => Attach("extend.opm.map_category", "AcRxUiPlacementAttribute", at => placement(at, category, Weight)).With(new { category });

    [Op("extend.property.display_as", "Attach a display name to a temporary class and read it back")]
    static object DisplayAs(Job job, string name = "AutocadMcp Display") => Attach("extend.property.display_as", "AcRxDisplayAsAttribute", at => displayAs(at, name));

    [Op("extend.property.units", "Attach a distance unit to a temporary class and read it back")]
    static object Units(Job job) => Attach("extend.property.units", "AcRxUnitTypeAttribute", at => unitType(at, Distance));

    [Op("extend.property.flags", "Attach the bit-flags mark to a temporary class and read it back")]
    static object Flags(Job job) => Attach("extend.property.flags", "AcRxFlagsAttribute", flags);

    [Op("extend.property.filepath", "Attach the file-path mark to a temporary class and read it back")]
    static object FilePath(Job job) => Attach("extend.property.filepath", "AcRxFilePathAttribute", filePath);

    [Op("extend.opm.dialog_property", "Attach the file-dialog mark to a temporary class and read it back")]
    static object Dialog(Job job) => Attach("extend.opm.dialog_property", "AcRxFilePathAttribute", filePath);

    [Op("extend.property.default_value", "Attach a default number to a temporary class and read it back")]
    static object DefaultValue(Job job, double value = 0) => Attach("extend.property.default_value", "AcRxDefaultValueAttribute", at => { var number = new RxValue(doubleType(), value); defaultValue(at, &number); });

    [Op("extend.property.localize_name", "Attach a localized-name resource number to a temporary class and read it back")]
    static object LocalizeName(Job job, int resourceId = 1) => Attach("extend.property.localize_name", "AcRxLocalizedNameAttribute", at => localizedName(at, (uint)resourceId));

    [Op("extend.property.com_name", "Attach a COM name to a temporary class and read it back")]
    static object NameForCom(Job job, string name = ComName) => Attach("extend.property.com_name", "AcRxCOMAttribute", at => com(at, name));

    [Op("extend.property.expose_to_com", "Attach a COM name to a temporary class and read it back")]
    static object ExposeToCom(Job job, string name = ComName) => Attach("extend.property.expose_to_com", "AcRxCOMAttribute", at => com(at, name));

    [Op("extend.property.refers_to", "Attach a reference path to a temporary class and read it back")]
    static object RefersTo(Job job, string path = Path) => Refer("extend.property.refers_to", path);

    [Op("extend.opm.property_expander", "Attach a reference path to a temporary class and read it back")]
    static object Expander(Job job, string refersTo = Path) => Refer("extend.opm.property_expander", refersTo);

    [Op("extend.opm.property_expression", "Attach a reference path to a temporary class and read it back")]
    static object Expression(Job job, string refersTo = Path) => Refer("extend.opm.property_expression", refersTo);

    [Op("extend.opm.register_provider", "Attach the dynamic-property mark to a temporary class and read it back")]
    static object Provider(Job job) => Attach("extend.opm.register_provider", "AcRxGenerateDynamicPropertiesAttribute", dynamicProperties);

    [Op("extend.opm.property_extension", "Attach the dynamic-property mark to a temporary class and read it back")]
    static object Extension(Job job) => Attach("extend.opm.property_extension", "AcRxGenerateDynamicPropertiesAttribute", dynamicProperties);

    [Op("extend.opm.per_instance_source", "Attach the dynamic-property mark to a temporary class and read it back")]
    static object PerInstance(Job job) => Attach("extend.opm.per_instance_source", "AcRxGenerateDynamicPropertiesAttribute", dynamicProperties);

    [Op("extend.property.enum_tag", "Build an enumeration tag, read its name back and delete it")]
    static object EnumTag(Job job, string tag = "AutocadMcpTag", double value = 1)
    {
        var number = new RxValue(doubleType(), value);
        var built = newMember(TwoPointers);
        enumTag(built, tag, &number);
        var name = new RxProperty(built).Name;
        deleteMember(built);
        return new { op = "extend.property.enum_tag", enum_tag = "AcRxEnumTag", tag_name = name, built = name == tag };
    }

    static object Describe(string op, string text) => Attach(op, "AcRxDescriptionAttribute", at => description(at, text));

    static object Refer(string op, string path) => Attach(op, "AcRxRefersToAttribute", at => refersTo(at, path));

    static Dictionary<string, object?> Attach(string op, string attribute, Action<nint> build)
    {
        var name = $"AutocadMcp_{op.Replace('.', '_')}";
        var made = newAcRxClass(name, "AcRxObject", 0, 0, 0, 0);
        if (made == 0) throw new OpError("NEWACRXCLASS_FAILED", $"could not create class {name}");
        acrxBuildClassHierarchy();
        var mark = (nint)NativeMemory.Alloc(TwoPointers);
        build(mark);
        var status = add(attributes(made), mark);
        var attached = status == ErrorStatus.OK && get(attributes(made), RxProperty.Class(attribute).UnmanagedObject) == mark;
        deleteAcRxClass(made);
        acrxBuildClassHierarchy();
        var report = new Dictionary<string, object?> { ["op"] = op, ["transient_class"] = name, ["attribute"] = attribute, ["add_status"] = (int)status, ["attached"] = attached };
        return attached ? report : throw new OpError("ATTRIBUTE_NOT_ATTACHED", $"{attribute} did not stay on {name}: {status}", report);
    }

    [DllImport(Core, EntryPoint = "?newAcRxClass@@YAPEAVAcRxClass@@PEB_W0GP6APEAVAcRxObject@@XZ00@Z", CharSet = CharSet.Unicode)] static extern nint newAcRxClass(string name, string parent, ushort proxyFlags, nint create, nint dxfName, nint appName);
    [DllImport(Core, EntryPoint = "?deleteAcRxClass@@YAXPEAVAcRxClass@@@Z")] static extern void deleteAcRxClass(nint made);
    [DllImport(Core, EntryPoint = "?acrxBuildClassHierarchy@@YAXXZ")] static extern void acrxBuildClassHierarchy();
    [DllImport(Core, EntryPoint = "?attributes@AcRxClass@@QEAAAEAVAcRxAttributeCollection@@XZ")] static extern nint attributes(nint owner);
    [DllImport(Core, EntryPoint = "?add@AcRxAttributeCollection@@QEAA?AW4ErrorStatus@Acad@@PEBVAcRxAttribute@@@Z")] static extern ErrorStatus add(nint attributes, nint attribute);
    [DllImport(Core, EntryPoint = "?get@AcRxAttributeCollection@@QEAAPEAVAcRxAttribute@@PEBVAcRxClass@@@Z")] static extern nint get(nint attributes, nint type);
    [DllImport(Core, EntryPoint = "??0AcRxDescriptionAttribute@@QEAA@PEB_W@Z", CharSet = CharSet.Unicode)] static extern void description(nint at, string text);
    [DllImport(Core, EntryPoint = "??0AcRxUiPlacementAttribute@@QEAA@PEB_WI@Z", CharSet = CharSet.Unicode)] static extern void placement(nint at, string category, uint weight);
    [DllImport(Core, EntryPoint = "??0AcRxDisplayAsAttribute@@QEAA@PEB_W@Z", CharSet = CharSet.Unicode)] static extern void displayAs(nint at, string name);
    [DllImport(Core, EntryPoint = "??0AcRxUnitTypeAttribute@@QEAA@W4UnitType@0@@Z")] static extern void unitType(nint at, int unit);
    [DllImport(Core, EntryPoint = "??0AcRxFlagsAttribute@@QEAA@XZ")] static extern void flags(nint at);
    [DllImport(Core, EntryPoint = "??0AcRxFilePathAttribute@@QEAA@XZ")] static extern void filePath(nint at);
    [DllImport(Core, EntryPoint = "??0AcRxDefaultValueAttribute@@QEAA@AEBVAcRxValue@@@Z")] static extern void defaultValue(nint at, RxValue* value);
    [DllImport(Core, EntryPoint = "??0AcRxLocalizedNameAttribute@@QEAA@I@Z")] static extern void localizedName(nint at, uint resource);
    [DllImport(Core, EntryPoint = "??0AcRxCOMAttribute@@QEAA@PEB_W@Z", CharSet = CharSet.Unicode)] static extern void com(nint at, string name);
    [DllImport(Core, EntryPoint = "??0AcRxRefersToAttribute@@QEAA@PEB_W@Z", CharSet = CharSet.Unicode)] static extern void refersTo(nint at, string path);
    [DllImport(Core, EntryPoint = "??0AcRxGenerateDynamicPropertiesAttribute@@QEAA@XZ")] static extern void dynamicProperties(nint at);
    [DllImport(Core, EntryPoint = "??0AcRxEnumTag@@QEAA@PEB_WAEBVAcRxValue@@@Z", CharSet = CharSet.Unicode)] static extern void enumTag(nint at, string name, RxValue* value);
    [DllImport(Core, EntryPoint = "??2AcRxMember@@SAPEAX_K@Z")] static extern nint newMember(long size);
    [DllImport(Core, EntryPoint = "?deleteMember@AcRxMember@@SAXPEBV1@@Z")] static extern void deleteMember(nint member);
    [DllImport(Core, EntryPoint = "?value@?$Desc@N@AcRxValueType@@SAAEBV2@XZ")] static extern nint doubleType();
}
