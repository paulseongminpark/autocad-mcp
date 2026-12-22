#include "Record.h"

static constexpr Adesk::Int16 currentVersion = 1;

static bool readInt16(AcDbDxfFiler* filer, Adesk::Int16& to)
{
    resbuf item;
    if (filer->readResBuf(&item) != Acad::eOk) return false;
    if (item.restype != AcDb::kDxfInt16)
    {
        filer->pushBackItem();
        return false;
    }
    to = item.resval.rint;
    return true;
}

ACRX_DXF_DEFINE_MEMBERS(AutocadMcpRecord, AcDbObject, AcDb::kDHL_CURRENT, AcDb::kMReleaseCurrent, 0,
    AUTOCAD_MCPRECORD, AutocadMcpObjects|Product Desc: AutoCAD MCP custom objects|Company: AutoCAD MCP)

Adesk::Int16 AutocadMcpRecord::value() const
{
    assertReadEnabled();
    return value_;
}

void AutocadMcpRecord::setValue(Adesk::Int16 value)
{
    assertWriteEnabled(false, true);
    if (auto* undo = undoFiler())
    {
        undo->writeAddress(desc());
        undo->writeInt16(value_);
    }
    value_ = value;
}

Acad::ErrorStatus AutocadMcpRecord::applyPartialUndo(AcDbDwgFiler* undo, AcRxClass* owner)
{
    if (owner != desc()) return AcDbObject::applyPartialUndo(undo, owner);
    Adesk::Int16 before = 0;
    if (const auto status = undo->readInt16(&before); status != Acad::eOk) return status;
    setValue(before);
    return Acad::eOk;
}

Acad::ErrorStatus AutocadMcpRecord::dwgOutFields(AcDbDwgFiler* filer) const
{
    assertReadEnabled();
    if (const auto status = AcDbObject::dwgOutFields(filer); status != Acad::eOk) return status;
    filer->writeInt16(currentVersion);
    filer->writeInt16(value_);
    return filer->filerStatus();
}

Acad::ErrorStatus AutocadMcpRecord::dwgInFields(AcDbDwgFiler* filer)
{
    assertWriteEnabled();
    if (const auto status = AcDbObject::dwgInFields(filer); status != Acad::eOk) return status;
    Adesk::Int16 version = 0;
    filer->readInt16(&version);
    if (version > currentVersion) return Acad::eMakeMeProxy;
    filer->readInt16(&value_);
    return filer->filerStatus();
}

Acad::ErrorStatus AutocadMcpRecord::dxfOutFields(AcDbDxfFiler* filer) const
{
    assertReadEnabled();
    if (const auto status = AcDbObject::dxfOutFields(filer); status != Acad::eOk) return status;
    filer->writeItem(AcDb::kDxfSubclass, className());
    filer->writeInt16(AcDb::kDxfInt16, currentVersion);
    filer->writeInt16(AcDb::kDxfInt16, value_);
    return filer->filerStatus();
}

Acad::ErrorStatus AutocadMcpRecord::dxfInFields(AcDbDxfFiler* filer)
{
    assertWriteEnabled();
    if (const auto status = AcDbObject::dxfInFields(filer); status != Acad::eOk) return status;
    Adesk::Int16 version = 0;
    if (!filer->atSubclassData(className()) || !readInt16(filer, version)) return Acad::eBadDxfSequence;
    if (version > currentVersion) return Acad::eMakeMeProxy;
    return readInt16(filer, value_) ? filer->filerStatus() : Acad::eBadDxfSequence;
}
