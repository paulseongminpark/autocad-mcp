using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class GraphHeader
{
    public static void Write(Utf8JsonWriter w, Database db, Extents3d? shown)
    {
        using var _ = w.Object("database");
        w.Put("insbase", db.OwnInsbase());
        Range(w, "extents", shown?.MinPoint ?? new(1e20, 1e20, 1e20), shown?.MaxPoint ?? new(-1e20, -1e20, -1e20));
        Range(w, "extents_stored", db.Extmin, db.Extmax);
        using (w.Object("units"))
            w.Put("insunits", (int)db.Insunits).Put("linear_units", db.Lunits).Put("angular_units", db.Aunits).Put("linear_precision", db.Luprec).Put("angular_precision", db.Auprec);
        using (w.Object("header_vars"))
        {
            w.Put("XCLIPFRAME", db.XclipFrame).Put("DGNFRAME", db.DgnFrame).Put("PDFFRAME", db.PdfFrame)
                .Put("LTSCALE", db.Ltscale).Put("PSLTSCALE", db.Psltscale).Put("MSLTSCALE", db.MsLtScale).Put("CELTSCALE", db.Celtscale)
                .Put("FILLMODE", db.Fillmode).Put("PLINEGEN", db.Plinegen).Put("INSUNITS", (int)db.Insunits).Put("MIRRTEXT", db.Mirrtext)
                .Put("ATTMODE", db.Attmode).Put("PDMODE", db.Pdmode).Put("PDSIZE", db.Pdsize).Put("TILEMODE", db.TileMode);
            foreach (var name in (string[])["WIPEOUTFRAME", "IMAGEFRAME", "FRAME"])
                if (db.Variable(name) is { } value) w.Put(name, value);
        }
        using (w.Object("modelspace_realized_extent_receipt"))
            w.Put("status", "BLOCKED").Put("reason_code", "NATIVE_EXACT_POPULATION_EXTENT_NOT_IMPLEMENTED")
                .Put("algorithm_id", "cadagent.e212_native_scene_v2.extent.unavailable.v1").Put("block_expanded", false).Put("paper_included", false)
                .Put("off_frozen_included_without_reading_style", true).Put("xref_mode", "none");
    }

    static void Range(Utf8JsonWriter w, string name, Point3d low, Point3d high)
    {
        using (w.Object(name)) w.Put("extmin", low).Put("extmax", high);
    }
}
