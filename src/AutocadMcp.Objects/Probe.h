#pragma once

#include "dbents.h"

class AutocadMcpProbe final : public AcDbEntity
{
public:
    ACRX_DECLARE_MEMBERS(AutocadMcpProbe);

    AcGePoint3d center() const;
    double size() const;
    Acad::ErrorStatus set(const AcGePoint3d& center, double size);

    Acad::ErrorStatus dwgInFields(AcDbDwgFiler* filer) override;
    Acad::ErrorStatus dwgOutFields(AcDbDwgFiler* filer) const override;
    Acad::ErrorStatus dxfInFields(AcDbDxfFiler* filer) override;
    Acad::ErrorStatus dxfOutFields(AcDbDxfFiler* filer) const override;

protected:
    Adesk::Boolean subWorldDraw(AcGiWorldDraw* draw) override;
    void subViewportDraw(AcGiViewportDraw* draw) override;
    Acad::ErrorStatus subGetGeomExtents(AcDbExtents& extents) const override;
    Acad::ErrorStatus subTransformBy(const AcGeMatrix3d& matrix) override;
    Acad::ErrorStatus subGetGripPoints(AcGePoint3dArray& points, AcDbIntArray& modes, AcDbIntArray& ids) const override;
    Acad::ErrorStatus subGetOsnapPoints(AcDb::OsnapMode mode, Adesk::GsMarker marker, const AcGePoint3d& pick, const AcGePoint3d& last,
        const AcGeMatrix3d& view, AcGePoint3dArray& points, AcDbIntArray& ids) const override;

private:
    AcDbCircle circle() const;

    AcGePoint3d center_;
    double size_ = 1.0;
};
