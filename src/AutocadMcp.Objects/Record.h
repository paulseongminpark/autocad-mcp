#pragma once

#include "dbmain.h"

class AutocadMcpRecord final : public AcDbObject
{
public:
    ACRX_DECLARE_MEMBERS(AutocadMcpRecord);

    Adesk::Int16 value() const;
    void setValue(Adesk::Int16 value);

    Acad::ErrorStatus applyPartialUndo(AcDbDwgFiler* undo, AcRxClass* owner) override;
    Acad::ErrorStatus dwgInFields(AcDbDwgFiler* filer) override;
    Acad::ErrorStatus dwgOutFields(AcDbDwgFiler* filer) const override;
    Acad::ErrorStatus dxfInFields(AcDbDxfFiler* filer) override;
    Acad::ErrorStatus dxfOutFields(AcDbDxfFiler* filer) const override;

private:
    Adesk::Int16 value_ = 0;
};
