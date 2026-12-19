#include "hooks.h"

#include <windows.h>

#include <array>
#include <atomic>
#include <cstdio>
#include <utility>

#include <openvr_driver.h>

#include "log.h"
#include "offset_store.h"

namespace oto::hooks {
namespace {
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
void** g_slot[kVersionCount] = {};
std::atomic<OffsetStore*> g_store{nullptr};
std::atomic<bool> g_stopping{false};

std::atomic<bool> g_active{false};

template <int I>
void Detour(void* self, uint32_t deviceIndex, const vr::DriverPose_t* pose, uint32_t poseSize)
{
    const PoseUpdatedFn original = g_original[I];
    OffsetStore* store = g_store.load(std::memory_order_acquire);
    if (store != nullptr && !g_stopping.load(std::memory_order_relaxed) && pose != nullptr &&
        poseSize == sizeof(vr::DriverPose_t)) {
        vr::DriverPose_t modified;
        if (store->Apply(deviceIndex, *pose, modified)) {
            original(self, deviceIndex, &modified, poseSize);
            return;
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

bool WriteSlot(void** slot, void* value)
{
    DWORD old = 0;
    if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) {
        return false;
    }
    InterlockedExchangePointer(slot, value);
    DWORD unused = 0;
    VirtualProtect(slot, sizeof(void*), old, &unused);
    return true;
}

} // namespace

void Install(OffsetStore* store)
{
    g_store.store(store, std::memory_order_release);
    g_stopping.store(false, std::memory_order_relaxed);

    bool hooked = false;
    for (int i = 0; i < kVersionCount; ++i) {
        const VersionEntry& entry = kVersions[i];
        void* iface = QueryInterface(entry.version);
        if (iface == nullptr) {
            OTO_LOGI("%s is not provided by this SteamVR.", entry.version);
            continue;
        }

        void** slot = &(*reinterpret_cast<void***>(iface))[entry.vtableIndex];

        bool shared = false;
        for (int j = 0; j < i; ++j) {
            if (g_slot[j] == slot) {
                OTO_LOGI("%s shares its vtable with %s; already hooked.", entry.version, kVersions[j].version);
                shared = true;
                break;
            }
        }
        if (shared) {
            continue;
        }

        g_original[i] = reinterpret_cast<PoseUpdatedFn>(*slot);
        if (!WriteSlot(slot, kDetours[i])) {
            OTO_LOGE("Failed to hook %s::TrackedDevicePoseUpdated (error %lu).", entry.version, GetLastError());
            g_original[i] = nullptr;
            continue;
        }
        g_slot[i] = slot;
        hooked = true;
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

    if (!hooked) {
        OTO_LOGE("No supported IVRServerDriverHost version could be hooked; offsets are disabled.");
    }

    g_active.store(hooked, std::memory_order_relaxed);
}

void Remove()
{
    g_stopping.store(true, std::memory_order_relaxed);
    for (int i = 0; i < kVersionCount; ++i) {
        if (g_slot[i] == nullptr) {
            continue;
        }
        if (*g_slot[i] == kDetours[i]) {
            WriteSlot(g_slot[i], reinterpret_cast<void*>(g_original[i]));
        } else {
            OTO_LOGW("%s::TrackedDevicePoseUpdated was replaced by another module; it is left as is.", kVersions[i].version);
        }
        g_slot[i] = nullptr;
    }
    Sleep(50);
    g_store.store(nullptr, std::memory_order_release);
    g_active.store(false, std::memory_order_relaxed);
}

bool IsActive()
{
    return g_active.load(std::memory_order_relaxed);
}

} // namespace oto::hooks
