#pragma once

#include <chrono>
#include <memory>
#include <mutex>
#include <string>

#include "config.h"
#include "offset_store.h"
#include "pipe_server.h"

namespace oto {
class Driver final : public PipeHandler {
public:
    Driver();
    ~Driver() override;

    void Start();
    void Stop();
    void RunFrame();

    std::string HandleLine(const std::string& line, PipeSession& session, bool& closeAfter) override;
    void OnTick() override;

private:
    nlohmann::json BuildStatus();
    void MarkDirty();
    void SaveNow();

    OffsetStore store_;
    PipeServer pipe_;

    std::wstring dataDir_;
    std::wstring configPath_;

    std::mutex saveMutex_;
    ConfigState configState_ = ConfigState::Ok;
    bool dirty_ = false;
    std::chrono::steady_clock::time_point lastChange_{};
    std::string lastSaveError_;
};

} // namespace oto
