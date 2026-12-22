#include "rxregsvc.h"

#include "Probe.h"
#include "Record.h"

#pragma comment(linker, "/export:acrxGetApiVersion,PRIVATE")

class AutocadMcpProbeProtocol final : public AcRxObject
{
public:
    ACRX_DECLARE_MEMBERS(AutocadMcpProbeProtocol);
};

ACRX_NO_CONS_DEFINE_MEMBERS(AutocadMcpProbeProtocol, AcRxObject)

static AutocadMcpProbeProtocol protocol;

extern "C"
{
__declspec(dllexport) Acad::ErrorStatus autocadMcpGetProbe(const AcDbObject* object, AcGePoint3d* center, double* size)
{
    const auto* probe = AutocadMcpProbe::cast(object);
    if (!probe) return Acad::eNotThatKindOfClass;
    if (!probe->isReadEnabled()) return Acad::eNotOpenForRead;
    *center = probe->center();
    *size = probe->size();
    return Acad::eOk;
}

__declspec(dllexport) Acad::ErrorStatus autocadMcpSetProbe(AcDbObject* object, const AcGePoint3d* center, double size)
{
    auto* probe = AutocadMcpProbe::cast(object);
    if (!probe) return Acad::eNotThatKindOfClass;
    if (!probe->isWriteEnabled()) return Acad::eNotOpenForWrite;
    return probe->set(*center, size);
}

__declspec(dllexport) Acad::ErrorStatus autocadMcpGetRecord(const AcDbObject* object, Adesk::Int16* value)
{
    const auto* record = AutocadMcpRecord::cast(object);
    if (!record) return Acad::eNotThatKindOfClass;
    if (!record->isReadEnabled()) return Acad::eNotOpenForRead;
    *value = record->value();
    return Acad::eOk;
}

__declspec(dllexport) Acad::ErrorStatus autocadMcpSetRecord(AcDbObject* object, Adesk::Int16 value)
{
    auto* record = AutocadMcpRecord::cast(object);
    if (!record) return Acad::eNotThatKindOfClass;
    if (!record->isWriteEnabled()) return Acad::eNotOpenForWrite;
    record->setValue(value);
    return Acad::eOk;
}

__declspec(dllexport) AcRx::AppRetCode acrxEntryPoint(AcRx::AppMsgCode message, void* application)
{
    switch (message)
    {
    case AcRx::kInitAppMsg:
        acrxUnlockApplication(application);
        acrxRegisterAppMDIAware(application);
        AutocadMcpProbe::rxInit();
        AutocadMcpRecord::rxInit();
        AutocadMcpProbeProtocol::rxInit();
        acrxBuildClassHierarchy();
        AutocadMcpProbe::desc()->addX(AutocadMcpProbeProtocol::desc(), &protocol);
        break;
    case AcRx::kUnloadAppMsg:
        AutocadMcpProbe::desc()->delX(AutocadMcpProbeProtocol::desc());
        deleteAcRxClass(AutocadMcpProbeProtocol::desc());
        deleteAcRxClass(AutocadMcpRecord::desc());
        deleteAcRxClass(AutocadMcpProbe::desc());
        acrxBuildClassHierarchy();
        break;
    default:
        break;
    }
    return AcRx::kRetOK;
}
}
