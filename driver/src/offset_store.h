#pragma once

#include <atomic>
#include <chrono>
#include <cstdint>
#include <map>
#include <mutex>
#include <string>

#include <openvr_driver.h>

namespace oto {
struct Transform {
    double yaw = 0.0;
    double pitch = 0.0;
    double roll = 0.0;
    double x = 0.0;
    double y = 0.0;
    double z = 0.0;
};

struct OffsetValues {
    bool enabled = true;
    Transform local;
    Transform world;
};

OffsetValues Sanitize(const OffsetValues& v);
bool IsIdentity(const OffsetValues& v);

using OffsetMap = std::map<std::string, OffsetValues>;

class OffsetStore {
public:
    static constexpr uint32_t kMaxDevices = vr::k_unMaxTrackedDeviceCount;

    OffsetStore();

    // Called from the pose hook: lock-free, no allocation.
    bool Apply(uint32_t deviceIndex, const vr::DriverPose_t& in, vr::DriverPose_t& out) noexcept;

    void ResolvePending();

    void ReplaceAll(const OffsetMap& offsets);
    void SetOffset(const std::string& serial, const OffsetValues& values);
    OffsetMap Snapshot() const;

private:
    enum State : uint8_t { kUnknown = 0, kPending = 1, kResolved = 2, kNoSerial = 3 };

    struct Slot {
        std::atomic<uint32_t> seq{0};
        std::atomic<bool> active{false};
        std::atomic<double> qw{1.0};
        std::atomic<double> qx{0.0};
        std::atomic<double> qy{0.0};
        std::atomic<double> qz{0.0};
        std::atomic<double> tx{0.0};
        std::atomic<double> ty{0.0};
        std::atomic<double> tz{0.0};
        std::atomic<double> wqw{1.0};
        std::atomic<double> wqx{0.0};
        std::atomic<double> wqy{0.0};
        std::atomic<double> wqz{0.0};
        std::atomic<double> wtx{0.0};
        std::atomic<double> wty{0.0};
        std::atomic<double> wtz{0.0};
    };

    void PublishLocked(uint32_t deviceIndex);

    Slot slots_[kMaxDevices];
    std::atomic<uint8_t> state_[kMaxDevices];

    mutable std::mutex mutex_;
    std::string serial_[kMaxDevices];
    OffsetMap offsets_;

    std::chrono::steady_clock::time_point nextRetry_[kMaxDevices];
    uint32_t attempts_[kMaxDevices] = {};
};

} // namespace oto
