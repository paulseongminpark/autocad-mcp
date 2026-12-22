using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class GraphHeader
{
    public static void Write(Utf8JsonWriter w, Database db)
    {
        using var _ = w.Object("database");
        w.Put("insbase", db.OwnInsbase());
        using (w.Object("extents")) w.Put("extmin", db.Extmin).Put("extmax", db.Extmax);
        using (w.Object("units"))
            w.Put("insunits", (int)db.Insunits).Put("linear_units", db.Lunits).Put("angular_units", db.Aunits).Put("linear_precision", db.Luprec).Put("angular_precision", db.Auprec);
        using (w.Object("header_vars"))
        {
            w.Put("XCLIPFRAME", db.XclipFrame).Put("DGNFRAME", db.DgnFrame).Put("PDFFRAME", db.PdfFrame)
                .Put("LTSCALE", db.Ltscale).Put("PSLTSCALE", db.Psltscale).Put("MSLTSCALE", db.MsLtScale).Put("CELTSCALE", db.Celtscale)
                .Put("FILLMODE", db.Fillmode).Put("PLINEGEN", db.Plinegen).Put("INSUNITS", (int)db.Insunits).Put("MIRRTEXT", db.Mirrtext)
                .Put("ATTMODE", db.Attmode).Put("PDMODE", db.Pdmode).Put("PDSIZE", db.Pdsize);
            foreach (var name in (string[])["WIPEOUTFRAME", "IMAGEFRAME", "FRAME"])
                if (db.Variable(name) is { } value) w.Put(name, value);
        }
        using (w.Object("modelspace_realized_extent_receipt"))
            w.Put("status", "BLOCKED").Put("reason_code", "NATIVE_EXACT_POPULATION_EXTENT_NOT_IMPLEMENTED")
                .Put("algorithm_id", "cadagent.e212_native_scene_v2.extent.unavailable.v1").Put("block_expanded", false).Put("paper_included", false)
                .Put("off_frozen_included_without_reading_style", true).Put("xref_mode", "none");
    }
}
