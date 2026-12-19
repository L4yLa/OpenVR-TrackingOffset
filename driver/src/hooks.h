#pragma once

#include <atomic>
#include <cstdint>
#include <string>
#include <vector>

namespace oto {
class OffsetStore;

namespace hooks {
struct Status {
    std::vector<std::string> hooked;
};

void Install(OffsetStore* store);

void Remove();

Status GetStatus();

extern std::atomic<bool> g_poseSizeMismatch;

uint32_t MismatchedPoseSize(uint32_t deviceIndex);

struct PoseStats {
    uint32_t good = 0;
    uint32_t bad = 0;
    bool nullPose = false;
};

PoseStats GetPoseStats(uint32_t deviceIndex);

enum class MismatchMode : int { PassThrough = 0, Drop = 1 };

void SetMismatchMode(MismatchMode mode);

void SetDropInvalid(uint32_t deviceIndex);
MismatchMode GetMismatchMode();

} // namespace hooks
} // namespace oto
