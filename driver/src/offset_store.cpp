#include "offset_store.h"

#include <algorithm>
#include <cmath>

#include "log.h"
#include "protocol.h"
#include "vrmath.h"

namespace oto {
namespace {
constexpr auto kRetryInterval = std::chrono::seconds(1);
constexpr uint32_t kMaxAttempts = 60;

double Clamp(double v, double limit)
{
    if (!std::isfinite(v)) {
        return 0.0;
    }
    return std::clamp(v, -limit, limit);
}

std::string ReadSerial(uint32_t deviceIndex)
{
    const vr::PropertyContainerHandle_t container = vr::VRProperties()->TrackedDeviceToPropertyContainer(deviceIndex);
    if (container == vr::k_ulInvalidPropertyContainer) {
        return {};
    }
    char buffer[vr::k_unMaxPropertyStringSize] = {};
    vr::ETrackedPropertyError err = vr::TrackedProp_Success;
    vr::VRProperties()->GetStringProperty(container, vr::Prop_SerialNumber_String, buffer, sizeof(buffer), &err);
    if (err != vr::TrackedProp_Success) {
        return {};
    }
    return std::string(buffer);
}

} // namespace

Transform Sanitize(const Transform& v)
{
    return Transform{
        Clamp(v.yaw, kMaxAngleDeg),
        Clamp(v.pitch, kMaxAngleDeg),
        Clamp(v.roll, kMaxAngleDeg),
        Clamp(v.x, kMaxTranslationMm),
        Clamp(v.y, kMaxTranslationMm),
        Clamp(v.z, kMaxTranslationMm),
    };
}

bool IsIdentity(const Transform& v)
{
    return v.yaw == 0.0 && v.pitch == 0.0 && v.roll == 0.0 && v.x == 0.0 && v.y == 0.0 && v.z == 0.0;
}

OffsetValues Sanitize(const OffsetValues& v)
{
    return OffsetValues{v.enabled, Sanitize(v.local), Sanitize(v.world)};
}

bool IsIdentity(const OffsetValues& v)
{
    return IsIdentity(v.local) && IsIdentity(v.world);
}

OffsetStore::OffsetStore()
{
    for (auto& s : state_) {
        s.store(kUnknown, std::memory_order_relaxed);
    }
}

bool OffsetStore::Apply(uint32_t deviceIndex, const vr::DriverPose_t& in, vr::DriverPose_t& out) noexcept
{
    if (deviceIndex >= kMaxDevices) {
        return false;
    }

    uint8_t state = state_[deviceIndex].load(std::memory_order_relaxed);
    if (state == kUnknown) {
        state_[deviceIndex].compare_exchange_strong(state, kPending, std::memory_order_relaxed);
        return false;
    }
    if (state != kResolved) {
        return false;
    }

    Slot& slot = slots_[deviceIndex];
    for (int attempt = 0; attempt < 2; ++attempt) {
        const uint32_t s1 = slot.seq.load(std::memory_order_acquire);
        if ((s1 & 1u) != 0) {
            continue;
        }
        const bool active = slot.active.load(std::memory_order_relaxed);
        const vr::HmdQuaternion_t q{
            slot.qw.load(std::memory_order_relaxed),
            slot.qx.load(std::memory_order_relaxed),
            slot.qy.load(std::memory_order_relaxed),
            slot.qz.load(std::memory_order_relaxed),
        };
        const Vec3 t{
            slot.tx.load(std::memory_order_relaxed),
            slot.ty.load(std::memory_order_relaxed),
            slot.tz.load(std::memory_order_relaxed),
        };
        const vr::HmdQuaternion_t wq{
            slot.wqw.load(std::memory_order_relaxed),
            slot.wqx.load(std::memory_order_relaxed),
            slot.wqy.load(std::memory_order_relaxed),
            slot.wqz.load(std::memory_order_relaxed),
        };
        const Vec3 wt{
            slot.wtx.load(std::memory_order_relaxed),
            slot.wty.load(std::memory_order_relaxed),
            slot.wtz.load(std::memory_order_relaxed),
        };
        std::atomic_thread_fence(std::memory_order_acquire);
        const uint32_t s2 = slot.seq.load(std::memory_order_relaxed);
        if (s1 != s2) {
            continue;
        }
        if (!active) {
            return false;
        }
        out = in;
        ApplyLocalOffset(out, q, t);
        ApplyWorldOffset(out, wq, wt);
        return true;
    }
    return false;
}

void OffsetStore::ResolvePending()
{
    const auto now = std::chrono::steady_clock::now();
    for (uint32_t i = 0; i < kMaxDevices; ++i) {
        if (state_[i].load(std::memory_order_relaxed) != kPending) {
            continue;
        }
        if (now < nextRetry_[i]) {
            continue;
        }

        const std::string serial = ReadSerial(i);
        if (serial.empty()) {
            nextRetry_[i] = now + kRetryInterval;
            if (++attempts_[i] >= kMaxAttempts) {
                state_[i].store(kNoSerial, std::memory_order_relaxed);
                OTO_LOGW("Device %u has no readable serial number; offsets cannot be applied to it.", i);
            }
            continue;
        }

        {
            std::lock_guard lock(mutex_);
            serial_[i] = serial;
            PublishLocked(i);
        }
        state_[i].store(kResolved, std::memory_order_relaxed);
        OTO_LOGI("Device %u resolved: serial=%s", i, serial.c_str());
    }
}

void OffsetStore::ReplaceAll(const OffsetMap& offsets)
{
    std::lock_guard lock(mutex_);
    offsets_.clear();
    for (const auto& [serial, values] : offsets) {
        offsets_[serial] = Sanitize(values);
    }
    for (uint32_t i = 0; i < kMaxDevices; ++i) {
        if (!serial_[i].empty()) {
            PublishLocked(i);
        }
    }
}

void OffsetStore::SetOffset(const std::string& serial, const OffsetValues& values)
{
    std::lock_guard lock(mutex_);
    offsets_[serial] = Sanitize(values);
    for (uint32_t i = 0; i < kMaxDevices; ++i) {
        if (serial_[i] == serial) {
            PublishLocked(i);
        }
    }
}

OffsetMap OffsetStore::Snapshot() const
{
    std::lock_guard lock(mutex_);
    return offsets_;
}

void OffsetStore::PublishLocked(uint32_t deviceIndex)
{
    bool active = false;
    vr::HmdQuaternion_t q{1.0, 0.0, 0.0, 0.0};
    Vec3 t{};
    vr::HmdQuaternion_t wq{1.0, 0.0, 0.0, 0.0};
    Vec3 wt{};

    const auto it = offsets_.find(serial_[deviceIndex]);
    if (it != offsets_.end() && it->second.enabled && !IsIdentity(it->second)) {
        const Transform& l = it->second.local;
        const Transform& w = it->second.world;
        active = true;
        q = QuatFromYawPitchRollDeg(l.yaw, l.pitch, l.roll);
        t = Vec3{l.x / 1000.0, l.y / 1000.0, l.z / 1000.0};
        wq = QuatFromYawPitchRollDeg(w.yaw, w.pitch, w.roll);
        wt = Vec3{w.x / 1000.0, w.y / 1000.0, w.z / 1000.0};
    }

    Slot& slot = slots_[deviceIndex];
    const uint32_t seq = slot.seq.load(std::memory_order_relaxed);
    slot.seq.store(seq + 1, std::memory_order_relaxed);
    std::atomic_thread_fence(std::memory_order_release);
    slot.active.store(active, std::memory_order_relaxed);
    slot.qw.store(q.w, std::memory_order_relaxed);
    slot.qx.store(q.x, std::memory_order_relaxed);
    slot.qy.store(q.y, std::memory_order_relaxed);
    slot.qz.store(q.z, std::memory_order_relaxed);
    slot.tx.store(t.x, std::memory_order_relaxed);
    slot.ty.store(t.y, std::memory_order_relaxed);
    slot.tz.store(t.z, std::memory_order_relaxed);
    slot.wqw.store(wq.w, std::memory_order_relaxed);
    slot.wqx.store(wq.x, std::memory_order_relaxed);
    slot.wqy.store(wq.y, std::memory_order_relaxed);
    slot.wqz.store(wq.z, std::memory_order_relaxed);
    slot.wtx.store(wt.x, std::memory_order_relaxed);
    slot.wty.store(wt.y, std::memory_order_relaxed);
    slot.wtz.store(wt.z, std::memory_order_relaxed);
    slot.seq.store(seq + 2, std::memory_order_release);
}

} // namespace oto
