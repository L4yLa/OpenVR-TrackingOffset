#include "pipe_server.h"

#include "log.h"
#include "protocol.h"

namespace oto {
namespace {
constexpr DWORD kBufferSize = 64 * 1024;
constexpr size_t kMaxLineBytes = 64 * 1024;
constexpr DWORD kTickMs = 500;
constexpr DWORD kRetryCreateMs = 5000;
constexpr DWORD kWriteTimeoutMs = 1000;

} // namespace

PipeServer::PipeServer(PipeHandler& handler) : handler_(handler) {}

PipeServer::~PipeServer()
{
    Stop();
}

void PipeServer::Start()
{
    stopEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    ioEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (stopEvent_ == nullptr || ioEvent_ == nullptr) {
        OTO_LOGE("Failed to create pipe events (error %lu); the dashboard app cannot connect.", GetLastError());
        return;
    }
    thread_ = std::thread([this] { Run(); });
}

void PipeServer::Stop()
{
    if (stopEvent_ != nullptr) {
        SetEvent(stopEvent_);
    }
    if (thread_.joinable()) {
        thread_.join();
    }
    if (ioEvent_ != nullptr) {
        CloseHandle(ioEvent_);
        ioEvent_ = nullptr;
    }
    if (stopEvent_ != nullptr) {
        CloseHandle(stopEvent_);
        stopEvent_ = nullptr;
    }
}

bool PipeServer::WaitFor(HANDLE event)
{
    const HANDLE handles[2] = {stopEvent_, event};
    for (;;) {
        const DWORD w = WaitForMultipleObjects(2, handles, FALSE, kTickMs);
        handler_.OnTick();
        if (w == WAIT_OBJECT_0) {
            return false;
        }
        if (w == WAIT_OBJECT_0 + 1) {
            return true;
        }
        if (w == WAIT_FAILED) {
            return false;
        }
    }
}

void PipeServer::Run()
{
    while (WaitForSingleObject(stopEvent_, 0) != WAIT_OBJECT_0) {
        HANDLE pipe = CreateNamedPipeW(
            kPipeName,
            PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1, kBufferSize, kBufferSize, 0, nullptr);

        if (pipe == INVALID_HANDLE_VALUE) {
            if (log::Once("pipe-create-failed")) {
                OTO_LOGE("Cannot create the control pipe (error %lu); retrying every %lu ms.", GetLastError(),
                         kRetryCreateMs);
            }
            const DWORD w = WaitForSingleObject(stopEvent_, kRetryCreateMs);
            handler_.OnTick();
            if (w == WAIT_OBJECT_0) {
                break;
            }
            continue;
        }
        log::Reset("pipe-create-failed");

        OVERLAPPED ov{};
        ov.hEvent = ioEvent_;
        ResetEvent(ioEvent_);

        bool connected = false;
        if (ConnectNamedPipe(pipe, &ov)) {
            connected = true;
        } else {
            const DWORD err = GetLastError();
            if (err == ERROR_PIPE_CONNECTED) {
                connected = true;
            } else if (err == ERROR_IO_PENDING) {
                if (WaitFor(ioEvent_)) {
                    DWORD n = 0;
                    connected = GetOverlappedResult(pipe, &ov, &n, FALSE) != FALSE;
                } else {
                    CancelIoEx(pipe, &ov);
                    DWORD n = 0;
                    GetOverlappedResult(pipe, &ov, &n, TRUE);
                }
            } else if (log::Once("pipe-connect-failed")) {
                OTO_LOGE("ConnectNamedPipe failed (error %lu).", err);
            }
        }

        if (connected) {
            if (log::Once("app-connected")) {
                OTO_LOGI("Dashboard app connected.");
            }
            Serve(pipe);
            if (log::Once("app-disconnected")) {
                OTO_LOGI("Dashboard app disconnected.");
            }
        }

        DisconnectNamedPipe(pipe);
        CloseHandle(pipe);
    }
}

void PipeServer::Serve(HANDLE pipe)
{
    PipeSession session;
    std::string pending;
    char buffer[4096];

    for (;;) {
        OVERLAPPED ov{};
        ov.hEvent = ioEvent_;
        ResetEvent(ioEvent_);

        if (!ReadFile(pipe, buffer, sizeof(buffer), nullptr, &ov)) {
            const DWORD err = GetLastError();
            if (err != ERROR_IO_PENDING) {
                return;
            }
            if (!WaitFor(ioEvent_)) {
                CancelIoEx(pipe, &ov);
                DWORD n = 0;
                GetOverlappedResult(pipe, &ov, &n, TRUE);
                return;
            }
        }

        DWORD read = 0;
        if (!GetOverlappedResult(pipe, &ov, &read, FALSE)) {
            return;
        }
        if (read == 0) {
            continue;
        }
        pending.append(buffer, read);

        size_t start = 0;
        for (;;) {
            const size_t nl = pending.find('\n', start);
            if (nl == std::string::npos) {
                break;
            }
            std::string line = pending.substr(start, nl - start);
            start = nl + 1;
            if (!line.empty() && line.back() == '\r') {
                line.pop_back();
            }
            if (line.empty()) {
                continue;
            }

            bool closeAfter = false;
            const std::string response = handler_.HandleLine(line, session, closeAfter);
            if (!WriteLine(pipe, response) || closeAfter) {
                return;
            }
        }
        pending.erase(0, start);

        if (pending.size() > kMaxLineBytes) {
            OTO_LOGW("Request line exceeded %zu bytes; disconnecting the client.", kMaxLineBytes);
            return;
        }
    }
}

bool PipeServer::WriteLine(HANDLE pipe, const std::string& line)
{
    const std::string data = line + "\n";

    OVERLAPPED ov{};
    ov.hEvent = ioEvent_;
    ResetEvent(ioEvent_);

    if (!WriteFile(pipe, data.data(), static_cast<DWORD>(data.size()), nullptr, &ov)) {
        if (GetLastError() != ERROR_IO_PENDING) {
            return false;
        }
        const HANDLE handles[2] = {stopEvent_, ioEvent_};
        const DWORD w = WaitForMultipleObjects(2, handles, FALSE, kWriteTimeoutMs);
        if (w != WAIT_OBJECT_0 + 1) {
            CancelIoEx(pipe, &ov);
            DWORD n = 0;
            GetOverlappedResult(pipe, &ov, &n, TRUE);
            return false;
        }
    }
    DWORD written = 0;
    return GetOverlappedResult(pipe, &ov, &written, FALSE) && written == data.size();
}

} // namespace oto
