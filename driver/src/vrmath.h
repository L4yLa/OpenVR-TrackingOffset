#pragma once

#include <cmath>
#include <openvr_driver.h>

namespace oto {
struct Vec3 {
    double x = 0.0;
    double y = 0.0;
    double z = 0.0;
};

inline vr::HmdQuaternion_t QuatMul(const vr::HmdQuaternion_t& a, const vr::HmdQuaternion_t& b) noexcept
{
    return {
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z,
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
        a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
    };
}

inline Vec3 QuatRotate(const vr::HmdQuaternion_t& q, const Vec3& v) noexcept
{
    const Vec3 t{
        2.0 * (q.y * v.z - q.z * v.y),
        2.0 * (q.z * v.x - q.x * v.z),
        2.0 * (q.x * v.y - q.y * v.x),
    };
    return {
        v.x + q.w * t.x + (q.y * t.z - q.z * t.y),
        v.y + q.w * t.y + (q.z * t.x - q.x * t.z),
        v.z + q.w * t.z + (q.x * t.y - q.y * t.x),
    };
}

inline vr::HmdQuaternion_t QuatAxisAngle(double ax, double ay, double az, double rad) noexcept
{
    const double s = std::sin(rad * 0.5);
    return {std::cos(rad * 0.5), ax * s, ay * s, az * s};
}

inline vr::HmdQuaternion_t QuatNormalize(const vr::HmdQuaternion_t& q) noexcept
{
    const double n = std::sqrt(q.w * q.w + q.x * q.x + q.y * q.y + q.z * q.z);
    if (!(n > 1e-12) || !std::isfinite(n)) {
        return {1.0, 0.0, 0.0, 0.0};
    }
    return {q.w / n, q.x / n, q.y / n, q.z / n};
}

inline vr::HmdQuaternion_t QuatFromYawPitchRollDeg(double yawDeg, double pitchDeg, double rollDeg) noexcept
{
    constexpr double kDegToRad = 3.14159265358979323846 / 180.0;
    const auto qy = QuatAxisAngle(0.0, 1.0, 0.0, yawDeg * kDegToRad);
    const auto qx = QuatAxisAngle(1.0, 0.0, 0.0, pitchDeg * kDegToRad);
    const auto qz = QuatAxisAngle(0.0, 0.0, 1.0, rollDeg * kDegToRad);
    return QuatNormalize(QuatMul(QuatMul(qy, qx), qz));
}

inline void ApplyLocalOffset(vr::DriverPose_t& pose, const vr::HmdQuaternion_t& ro, const Vec3& to) noexcept
{
    const vr::HmdQuaternion_t rd = QuatNormalize(pose.qDriverFromHeadRotation);
    const Vec3 rotated = QuatRotate(rd, to);

    pose.qDriverFromHeadRotation = QuatNormalize(QuatMul(rd, ro));
    pose.vecDriverFromHeadTranslation[0] += rotated.x;
    pose.vecDriverFromHeadTranslation[1] += rotated.y;
    pose.vecDriverFromHeadTranslation[2] += rotated.z;
}

inline void ApplyWorldOffset(vr::DriverPose_t& pose, const vr::HmdQuaternion_t& rw, const Vec3& tw) noexcept
{
    pose.qWorldFromDriverRotation = QuatNormalize(QuatMul(rw, QuatNormalize(pose.qWorldFromDriverRotation)));
    pose.vecWorldFromDriverTranslation[0] += tw.x;
    pose.vecWorldFromDriverTranslation[1] += tw.y;
    pose.vecWorldFromDriverTranslation[2] += tw.z;
}

} // namespace oto
