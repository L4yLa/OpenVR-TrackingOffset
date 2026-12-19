#include "driver.h"

#include "hooks.h"
#include "log.h"
#include "protocol.h"
#include "util.h"

namespace oto {
namespace {
constexpr const char* kPimaxTrackingSystem = "aapvr";
constexpr auto kSaveDelay = std::chrono::milliseconds(1500);
constexpr size_t kMaxSerialLength = 256;

nlohmann::json Error(const nlohmann::json& id, const char* code, const std::string& message = {})
{
    nlohmann::json r{{"type", "error"}, {"code", code}};
    if (!message.empty()) {
        r["message"] = message;
    }
    if (!id.is_null()) {
        r["id"] = id;
    }
    return r;
}

nlohmann::json WithId(nlohmann::json r, const nlohmann::json& id)
{
    if (!id.is_null()) {
        r["id"] = id;
    }
    return r;
}

} // namespace

Driver::Driver() : pipe_(*this) {}

Driver::~Driver()
{
    Stop();
}

void Driver::Start()
{
    dataDir_ = GetDataDirectory();
    if (!dataDir_.empty()) {
        log::Init(dataDir_ + L"\\driver.log");
        configPath_ = dataDir_ + L"\\offsets.json";
    }
    OTO_LOGI("OVR-TrackingOffset driver %s starting.", kDriverVersion);
    if (dataDir_.empty()) {
        vr::VRDriverLog()->Log("OVR-TrackingOffset: cannot access %LOCALAPPDATA%; settings will not be saved.");
    }

    if (!configPath_.empty()) {
        ConfigLoadResult loaded = LoadConfig(configPath_);
        {
            std::lock_guard lock(saveMutex_);
            configState_ = loaded.state;
        }
        store_.ReplaceAll(loaded.offsets);
        hooks::SetMismatchMode(loaded.dropMismatchedPoses ? hooks::MismatchMode::Drop : hooks::MismatchMode::PassThrough);
    }

    hooks::Install(&store_);
    pipe_.Start();
}

void Driver::Stop()
{
    pipe_.Stop();
    hooks::Remove();
    SaveNow();
    OTO_LOGI("OVR-TrackingOffset driver stopped.");
    log::Shutdown();
}

void Driver::RunFrame()
{
    store_.ResolvePending();

    if (hooks::g_poseSizeMismatch.load(std::memory_order_relaxed)) {
        ReportPoseSizeMismatches();
    }
}

void Driver::ReportPoseSizeMismatches()
{
    for (uint32_t i = 0; i < vr::k_unMaxTrackedDeviceCount; ++i) {
        const uint32_t size = hooks::MismatchedPoseSize(i);
        if (size == 0 || mismatchLogged_.test(i)) {
            continue;
        }
        mismatchLogged_.set(i);
        vr::PropertyContainerHandle_t c = vr::VRProperties()->TrackedDeviceToPropertyContainer(i);
        const std::string driver = vr::VRProperties()->GetStringProperty(c, vr::Prop_TrackingSystemName_String);
        const bool pimax = driver == kPimaxTrackingSystem;
        if (pimax) {
            hooks::SetDropInvalid(i);
        }
        std::string serial = vr::VRProperties()->GetStringProperty(c, vr::Prop_SerialNumber_String);
        if (serial.empty()) {
            continue;
        }
        OTO_LOGW("Device %u (serial=%s, system=%s) sends poses of %u bytes (expected %u, pose pointer %s); those calls are %s.",
            i, serial.c_str(), driver.c_str(), size, static_cast<uint32_t>(sizeof(vr::DriverPose_t)),
            hooks::GetPoseStats(i).nullPose ? "null" : "set", pimax ? "dropped" : "not modified");
        std::lock_guard lock(saveMutex_);
        mismatchSerials_[i] = serial;
    }

    const auto now = std::chrono::steady_clock::now();
    if (now >= nextBlockedCheck_) {
        nextBlockedCheck_ = now + std::chrono::seconds(1);
        std::lock_guard lock(saveMutex_);
        blockedIndices_.clear();
        for (const auto& [index, serial] : mismatchSerials_) {
            const hooks::PoseStats stats = hooks::GetPoseStats(index);
            const bool onlyMismatched = stats.bad != lastBad_[index] && stats.good == lastGood_[index];
            lastGood_[index] = stats.good;
            lastBad_[index] = stats.bad;
            if (onlyMismatched) {
                blockedIndices_.push_back(index);
            }
        }
    }
}

void Driver::MarkDirty()
{
    std::lock_guard lock(saveMutex_);
    dirty_ = true;
    lastChange_ = std::chrono::steady_clock::now();
}

void Driver::OnTick()
{
    bool due = false;
    {
        std::lock_guard lock(saveMutex_);
        due = dirty_ && std::chrono::steady_clock::now() - lastChange_ >= kSaveDelay;
    }
    if (due) {
        SaveNow();
    }
}

void Driver::SaveNow()
{
    std::lock_guard lock(saveMutex_);
    if (!dirty_ || configPath_.empty()) {
        return;
    }
    if (configState_ == ConfigState::UnsupportedVersion) {
        if (log::Once("save-skipped-unsupported")) {
            OTO_LOGW("Changes are not saved because the config file was written by a newer version.");
        }
        dirty_ = false;
        return;
    }
    if (configState_ == ConfigState::Broken) {
        if (!BackupBrokenConfig(configPath_)) {
            lastSaveError_ = "could not back up the broken config file";
            dirty_ = false;
            return;
        }
        configState_ = ConfigState::Ok;
    }

    std::string error;
    if (SaveConfig(configPath_, store_.Snapshot(), hooks::GetMismatchMode() == hooks::MismatchMode::Drop, error)) {
        if (!lastSaveError_.empty()) {
            OTO_LOGI("Config saved.");
        }
        lastSaveError_.clear();
        log::Reset("save-failed");
    } else {
        lastSaveError_ = error;
        if (log::Once("save-failed")) {
            OTO_LOGE("Failed to save config: %s", error.c_str());
        }
    }
    dirty_ = false;
}

nlohmann::json Driver::BuildStatus()
{
    const hooks::Status hs = hooks::GetStatus();
    nlohmann::json status{
        {"type", "status"},
        {"driverVersion", kDriverVersion},
        {"hook",
         {
             {"state", hs.hooked.empty() ? "inactive" : "active"},
         }},
    };
    std::lock_guard lock(saveMutex_);
    nlohmann::json mismatches = nlohmann::json::array();
    for (uint32_t index : blockedIndices_) {
        mismatches.push_back({{"index", index}, {"serial", mismatchSerials_[index]}});
    }
    status["poseSizeMismatchDevices"] = std::move(mismatches);
    status["mismatchMode"] = static_cast<int>(hooks::GetMismatchMode());
    status["config"] = {
        {"state", ConfigStateName(configState_)},
        {"lastSaveError", lastSaveError_},
    };
    return status;
}

std::string Driver::HandleLine(const std::string& line, PipeSession& session, bool& closeAfter)
{
    nlohmann::json id;
    try {
        const nlohmann::json req = nlohmann::json::parse(line, nullptr, false);
        if (req.is_discarded() || !req.is_object()) {
            return Error(id, "bad_request", "not a JSON object").dump();
        }
        if (const auto it = req.find("id"); it != req.end()) {
            id = *it;
        }
        const auto typeIt = req.find("type");
        if (typeIt == req.end() || !typeIt->is_string()) {
            return Error(id, "bad_request", "missing type").dump();
        }
        const std::string type = typeIt->get<std::string>();

        if (type == "hello") {
            const auto p = req.find("protocol");
            if (p == req.end() || !p->is_number_integer() || p->get<int>() != kProtocolVersion) {
                closeAfter = true;
                nlohmann::json r = Error(id, "protocol_mismatch");
                r["protocol"] = kProtocolVersion;
                return r.dump();
            }
            session.helloDone = true;
            return WithId({{"type", "hello"}, {"protocol", kProtocolVersion}, {"driverVersion", kDriverVersion}}, id)
                .dump();
        }

        if (!session.helloDone) {
            closeAfter = true;
            return Error(id, "hello_required").dump();
        }

        if (type == "getStatus") {
            return WithId(BuildStatus(), id).dump();
        }

        if (type == "getOffsets") {
            nlohmann::json devices = nlohmann::json::object();
            for (const auto& [serial, v] : store_.Snapshot()) {
                devices[serial] = OffsetToJson(v);
            }
            return WithId({{"type", "offsets"}, {"devices", devices}}, id).dump();
        }

        if (type == "setOffset") {
            const auto serialIt = req.find("serial");
            const auto offsetIt = req.find("offset");
            if (serialIt == req.end() || !serialIt->is_string() || offsetIt == req.end()) {
                return Error(id, "bad_request", "serial and offset are required").dump();
            }
            const std::string serial = serialIt->get<std::string>();
            if (serial.empty() || serial.size() > kMaxSerialLength) {
                return Error(id, "bad_request", "invalid serial").dump();
            }
            OffsetValues values;
            if (!OffsetFromJson(*offsetIt, values)) {
                return Error(id, "bad_request", "invalid offset").dump();
            }
            store_.SetOffset(serial, values);
            MarkDirty();
            return WithId({{"type", "ok"}, {"serial", serial}, {"offset", OffsetToJson(values)}}, id).dump();
        }

        if (type == "setMismatchMode") {
            const auto m = req.find("mode");
            if (m == req.end() || !m->is_number_integer() || m->get<int>() < 0 || m->get<int>() > 1) {
                return Error(id, "bad_request", "mode must be 0 or 1").dump();
            }
            hooks::SetMismatchMode(static_cast<hooks::MismatchMode>(m->get<int>()));
            MarkDirty();
            return WithId({{"type", "ok"}, {"mode", m->get<int>()}}, id).dump();
        }

        return Error(id, "unknown_type", type).dump();
    } catch (const std::exception& e) {
        if (log::Once("pipe-handler-exception")) {
            OTO_LOGE("Exception while handling a request: %s", e.what());
        }
        return Error(id, "internal_error").dump();
    } catch (...) {
        return Error(id, "internal_error").dump();
    }
}

} // namespace oto
