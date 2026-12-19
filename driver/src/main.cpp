#include <cstring>
#include <memory>

#include <openvr_driver.h>

#include "driver.h"

#if defined(_WIN32)
#define OTO_EXPORT extern "C" __declspec(dllexport)
#else
#define OTO_EXPORT extern "C" __attribute__((visibility("default")))
#endif

namespace {
class Provider final : public vr::IServerTrackedDeviceProvider {
public:
    vr::EVRInitError Init(vr::IVRDriverContext* pDriverContext) override
    {
        VR_INIT_SERVER_DRIVER_CONTEXT(pDriverContext);
        try {
            driver_ = std::make_unique<oto::Driver>();
            driver_->Start();
        } catch (...) {
            driver_.reset();
            vr::VRDriverLog()->Log("OVR-TrackingOffset: initialization failed; the driver is inactive.");
        }
        return vr::VRInitError_None;
    }

    void Cleanup() override
    {
        try {
            if (driver_) {
                driver_->Stop();
                driver_.reset();
            }
        } catch (...) {
        }
        VR_CLEANUP_SERVER_DRIVER_CONTEXT();
    }

    const char* const* GetInterfaceVersions() override { return vr::k_InterfaceVersions; }

    void RunFrame() override
    {
        if (driver_) {
            driver_->RunFrame();
        }
    }

    bool ShouldBlockStandbyMode() override { return false; }
    void EnterStandby() override {}
    void LeaveStandby() override {}

private:
    std::unique_ptr<oto::Driver> driver_;
};

Provider g_provider;

} // namespace

OTO_EXPORT void* HmdDriverFactory(const char* pInterfaceName, int* pReturnCode)
{
    if (std::strcmp(pInterfaceName, vr::IServerTrackedDeviceProvider_Version) == 0) {
        return &g_provider;
    }
    if (pReturnCode != nullptr) {
        *pReturnCode = vr::VRInitError_Init_InterfaceNotFound;
    }
    return nullptr;
}
