#include "hooks.h"

#include <windows.h>

#include <array>
#include <cstdio>
#include <mutex>
#include <utility>

#include <MinHook.h>
#include <openvr_driver.h>

#include "log.h"
#include "offset_store.h"

namespace oto::hooks {
std::atomic<bool> g_poseSizeMismatch{false};

namespace {
std::atomic<uint32_t> g_mismatchSize[vr::k_unMaxTrackedDeviceCount] = {};
std::atomic<uint32_t> g_goodCount[vr::k_unMaxTrackedDeviceCount] = {};
std::atomic<uint32_t> g_badCount[vr::k_unMaxTrackedDeviceCount] = {};
std::atomic<bool> g_nullPose[vr::k_unMaxTrackedDeviceCount] = {};
std::atomic<bool> g_dropInvalid[vr::k_unMaxTrackedDeviceCount] = {};
std::atomic<int> g_mismatchMode{static_cast<int>(MismatchMode::PassThrough)};

// TrackedDevicePoseUpdated vtable index per IVRServerDriverHost version.
struct VersionEntry {
    const char* version;
    int vtableIndex;
};

constexpr VersionEntry kVersions[] = {
    {"IVRServerDriverHost_006", 1},
    {"IVRServerDriverHost_005", 1},
    {"IVRServerDriverHost_004", 1},
};
constexpr int kVersionCount = static_cast<int>(sizeof(kVersions) / sizeof(kVersions[0]));

constexpr int kProbeFirst = 7;
constexpr int kProbeLast = 15;

using PoseUpdatedFn = void (*)(void* self, uint32_t deviceIndex, const vr::DriverPose_t* pose, uint32_t poseSize);

PoseUpdatedFn g_original[kVersionCount] = {};
void* g_target[kVersionCount] = {};
std::atomic<OffsetStore*> g_store{nullptr};
std::atomic<bool> g_stopping{false};
bool g_minHookReady = false;

std::mutex g_statusMutex;
Status g_status;

template <int I>
void Detour(void* self, uint32_t deviceIndex, const vr::DriverPose_t* pose, uint32_t poseSize)
{
    const PoseUpdatedFn original = g_original[I];
    const bool inDevice = deviceIndex < vr::k_unMaxTrackedDeviceCount;

    OffsetStore* store = g_store.load(std::memory_order_acquire);
    if (store != nullptr && !g_stopping.load(std::memory_order_relaxed)) {
        if (pose != nullptr && poseSize == sizeof(vr::DriverPose_t)) {
            if (inDevice) {
                g_goodCount[deviceIndex].fetch_add(1, std::memory_order_relaxed);
                if (g_mismatchSize[deviceIndex].load(std::memory_order_relaxed) != 0) {
                    g_mismatchSize[deviceIndex].store(0, std::memory_order_relaxed);
                }
            }
            vr::DriverPose_t modified;
            if (store->Apply(deviceIndex, *pose, modified)) {
                original(self, deviceIndex, &modified, poseSize);
                return;
            }
        } else {
            g_poseSizeMismatch.store(true, std::memory_order_relaxed);
            if (inDevice) {
                g_mismatchSize[deviceIndex].store(poseSize, std::memory_order_relaxed);
                g_badCount[deviceIndex].fetch_add(1, std::memory_order_relaxed);
                if (pose == nullptr) {
                    g_nullPose[deviceIndex].store(true, std::memory_order_relaxed);
                }
            }
            const auto mode = static_cast<MismatchMode>(g_mismatchMode.load(std::memory_order_relaxed));
            if (mode == MismatchMode::Drop || (inDevice && g_dropInvalid[deviceIndex].load(std::memory_order_relaxed))) {
                return;
            }
        }
    }
    original(self, deviceIndex, pose, poseSize);
}

template <int... I>
auto MakeDetours(std::integer_sequence<int, I...>)
{
    return std::array<void*, sizeof...(I)>{reinterpret_cast<void*>(&Detour<I>)...};
}

const auto kDetours = MakeDetours(std::make_integer_sequence<int, kVersionCount>{});

void* QueryInterface(const char* version)
{
    vr::EVRInitError err = vr::VRInitError_None;
    void* iface = vr::VRDriverContext()->GetGenericInterface(version, &err);
    if (err != vr::VRInitError_None) {
        return nullptr;
    }
    return iface;
}

} // namespace

void Install(OffsetStore* store)
{
    g_store.store(store, std::memory_order_release);
    g_stopping.store(false, std::memory_order_relaxed);

    const MH_STATUS init = MH_Initialize();
    if (init != MH_OK) {
        OTO_LOGE("MinHook initialization failed (%s); offsets are disabled.", MH_StatusToString(init));
        return;
    }
    g_minHookReady = true;

    Status status;
    for (int i = 0; i < kVersionCount; ++i) {
        const VersionEntry& entry = kVersions[i];
        void* iface = QueryInterface(entry.version);
        if (iface == nullptr) {
            OTO_LOGI("%s is not provided by this SteamVR.", entry.version);
            continue;
        }

        void** vtable = *reinterpret_cast<void***>(iface);
        void* target = vtable[entry.vtableIndex];

        bool shared = false;
        for (int j = 0; j < i; ++j) {
            if (g_target[j] == target) {
                OTO_LOGI("%s shares its implementation with %s; already hooked.", entry.version, kVersions[j].version);
                status.hooked.emplace_back(entry.version);
                shared = true;
                break;
            }
        }
        if (shared) {
            continue;
        }

        MH_STATUS st = MH_CreateHook(target, kDetours[i], reinterpret_cast<void**>(&g_original[i]));
        if (st == MH_OK) {
            st = MH_EnableHook(target);
        }
        if (st != MH_OK) {
            OTO_LOGE("Failed to hook %s::TrackedDevicePoseUpdated (%s).", entry.version, MH_StatusToString(st));
            MH_RemoveHook(target);
            continue;
        }
        g_target[i] = target;
        status.hooked.emplace_back(entry.version);
        OTO_LOGI("Hooked %s::TrackedDevicePoseUpdated.", entry.version);
    }

    for (int n = kProbeFirst; n <= kProbeLast; ++n) {
        char name[64];
        std::snprintf(name, sizeof(name), "IVRServerDriverHost_%03d", n);
        if (QueryInterface(name) != nullptr) {
            OTO_LOGW("SteamVR provides %s, which this version does not support. Devices whose drivers use it "
                     "are not offset.", name);
        }
    }

    if (status.hooked.empty()) {
        OTO_LOGE("No supported IVRServerDriverHost version could be hooked; offsets are disabled.");
    }

    std::lock_guard lock(g_statusMutex);
    g_status = std::move(status);
}

void Remove()
{
    g_stopping.store(true, std::memory_order_relaxed);
    if (g_minHookReady) {
        MH_DisableHook(MH_ALL_HOOKS);
        MH_Uninitialize();
        g_minHookReady = false;
        Sleep(50);
    }
    g_store.store(nullptr, std::memory_order_release);
    for (int i = 0; i < kVersionCount; ++i) {
        g_target[i] = nullptr;
        g_original[i] = nullptr;
    }
    std::lock_guard lock(g_statusMutex);
    g_status = Status{};
}

Status GetStatus()
{
    std::lock_guard lock(g_statusMutex);
    return g_status;
}

void SetDropInvalid(uint32_t deviceIndex)
{
    if (deviceIndex < vr::k_unMaxTrackedDeviceCount) {
        g_dropInvalid[deviceIndex].store(true, std::memory_order_relaxed);
    }
}

void SetMismatchMode(MismatchMode mode)
{
    g_mismatchMode.store(static_cast<int>(mode), std::memory_order_relaxed);
}

MismatchMode GetMismatchMode()
{
    return static_cast<MismatchMode>(g_mismatchMode.load(std::memory_order_relaxed));
}

PoseStats GetPoseStats(uint32_t deviceIndex)
{
    PoseStats stats;
    if (deviceIndex >= vr::k_unMaxTrackedDeviceCount) {
        return stats;
    }
    stats.good = g_goodCount[deviceIndex].load(std::memory_order_relaxed);
    stats.bad = g_badCount[deviceIndex].load(std::memory_order_relaxed);
    stats.nullPose = g_nullPose[deviceIndex].load(std::memory_order_relaxed);
    return stats;
}

uint32_t MismatchedPoseSize(uint32_t deviceIndex)
{
    return deviceIndex < vr::k_unMaxTrackedDeviceCount ? g_mismatchSize[deviceIndex].load(std::memory_order_relaxed) : 0;
}

} // namespace oto::hooks
