#include "Probe.h"

#include <cmath>

#include "acgi.h"
#include "dbproxy.h"
#include "geassign.h"
#include "rxprop.h"
#include "rxvalue.h"
#include "rxvaluetype.h"

static constexpr Adesk::Int16 currentVersion = 1;

class AutocadMcpProbeSize final : public AcRxProperty
{
public:
    static void addTo(AcRxMemberCollectionBuilder& members, void*)
    {
        auto* size = new AutocadMcpProbeSize;
        if (members.add(size) != Acad::eOk) deleteMember(size);
    }

protected:
    Acad::ErrorStatus subGetValue(const AcRxObject* object, AcRxValue& value) const override
    {
        const auto* probe = AutocadMcpProbe::cast(object);
        if (!probe) return Acad::eNotThatKindOfClass;
        value = probe->size();
        return Acad::eOk;
    }

    Acad::ErrorStatus subSetValue(AcRxObject* object, const AcRxValue& value) const override
    {
        auto* probe = AutocadMcpProbe::cast(object);
        const auto* size = rxvalue_cast<double>(&value);
        return probe && size ? probe->set(probe->center(), *size) : Acad::eInvalidInput;
    }

private:
    AutocadMcpProbeSize() : AcRxProperty(ACRX_T("Size"), AcRxValueType::Desc<double>::value()) {}
};

ACRX_DXF_DEFINE_MEMBERS_WITH_PROPERTIES(AutocadMcpProbe, AcDbEntity, AcDb::kDHL_CURRENT, AcDb::kMReleaseCurrent, AcDbProxyEntity::kAllAllowedBits,
    AUTOCAD_MCPPROBE, AutocadMcpObjects|Product Desc: AutoCAD MCP custom objects|Company: AutoCAD MCP, AutocadMcpProbeSize::addTo)

AcGePoint3d AutocadMcpProbe::center() const
{
    assertReadEnabled();
    return center_;
}

double AutocadMcpProbe::size() const
{
    assertReadEnabled();
    return size_;
}

Acad::ErrorStatus AutocadMcpProbe::set(const AcGePoint3d& center, double size)
{
    if (!std::isfinite(size) || size <= 0.0) return Acad::eInvalidInput;
    assertWriteEnabled();
    center_ = center;
    size_ = size;
    return Acad::eOk;
}

Acad::ErrorStatus AutocadMcpProbe::dwgOutFields(AcDbDwgFiler* filer) const
{
    assertReadEnabled();
    if (const auto status = AcDbEntity::dwgOutFields(filer); status != Acad::eOk) return status;
    filer->writeInt16(currentVersion);
    filer->writePoint3d(center_);
    filer->writeDouble(size_);
    return filer->filerStatus();
}

Acad::ErrorStatus AutocadMcpProbe::dwgInFields(AcDbDwgFiler* filer)
{
    assertWriteEnabled();
    if (const auto status = AcDbEntity::dwgInFields(filer); status != Acad::eOk) return status;
    Adesk::Int16 version = 0;
    filer->readInt16(&version);
    if (version > currentVersion) return Acad::eMakeMeProxy;
    filer->readPoint3d(&center_);
    filer->readDouble(&size_);
    return filer->filerStatus();
}

Acad::ErrorStatus AutocadMcpProbe::dxfOutFields(AcDbDxfFiler* filer) const
{
    assertReadEnabled();
    if (const auto status = AcDbEntity::dxfOutFields(filer); status != Acad::eOk) return status;
    filer->writeItem(AcDb::kDxfSubclass, className());
    filer->writeInt16(AcDb::kDxfInt16, currentVersion);
    filer->writePoint3d(AcDb::kDxfXCoord, center_);
    filer->writeDouble(AcDb::kDxfReal, size_);
    return filer->filerStatus();
}

Acad::ErrorStatus AutocadMcpProbe::dxfInFields(AcDbDxfFiler* filer)
{
    assertWriteEnabled();
    if (const auto status = AcDbEntity::dxfInFields(filer); status != Acad::eOk) return status;
    if (!filer->atSubclassData(className())) return Acad::eBadDxfSequence;
    AcGePoint3d center = center_;
    double size = size_;
    resbuf item;
    while (filer->readResBuf(&item) == Acad::eOk)
        switch (item.restype)
        {
        case AcDb::kDxfInt16:
            if (item.resval.rint > currentVersion) return Acad::eMakeMeProxy;
            break;
        case AcDb::kDxfXCoord:
            center = asPnt3d(item.resval.rpoint);
            break;
        case AcDb::kDxfReal:
            size = item.resval.rreal;
            break;
        default:
            filer->pushBackItem();
            return Acad::eInvalidDxfCode;
        }
    if (const auto status = filer->filerStatus(); status != Acad::eOk) return status;
    return set(center, size);
}

AcDbCircle AutocadMcpProbe::circle() const
{
    assertReadEnabled();
    return AcDbCircle(center_, AcGeVector3d::kZAxis, size_);
}

Adesk::Boolean AutocadMcpProbe::subWorldDraw(AcGiWorldDraw* draw)
{
    AcDbCircle shape = circle();
    shape.setPropertiesFrom(this);
    return shape.worldDraw(draw);
}

void AutocadMcpProbe::subViewportDraw(AcGiViewportDraw* draw)
{
    assertReadEnabled();
    const AcGeVector3d x = AcGeVector3d::kXAxis * size_ * 0.2, y = AcGeVector3d::kYAxis * size_ * 0.2;
    const AcGePoint3d diamond[] = {center_ + y, center_ + x, center_ - y, center_ - x, center_ + y};
    draw->geometry().polyline(5, diamond);
}

Acad::ErrorStatus AutocadMcpProbe::subGetGeomExtents(AcDbExtents& extents) const
{
    return circle().getGeomExtents(extents);
}

Acad::ErrorStatus AutocadMcpProbe::subTransformBy(const AcGeMatrix3d& matrix)
{
    if (!matrix.isUniScaledOrtho()) return Acad::eCannotScaleNonUniformly;
    const auto status = set(matrix * center_, size_ * matrix.scale());
    return status == Acad::eOk ? xDataTransformBy(matrix) : status;
}

Acad::ErrorStatus AutocadMcpProbe::subGetGripPoints(AcGePoint3dArray& points, AcDbIntArray& modes, AcDbIntArray& ids) const
{
    return circle().getGripPoints(points, modes, ids);
}

Acad::ErrorStatus AutocadMcpProbe::subGetOsnapPoints(AcDb::OsnapMode mode, Adesk::GsMarker marker, const AcGePoint3d& pick, const AcGePoint3d& last,
    const AcGeMatrix3d& view, AcGePoint3dArray& points, AcDbIntArray& ids) const
{
    return circle().getOsnapPoints(mode, marker, pick, last, view, points, ids);
}
