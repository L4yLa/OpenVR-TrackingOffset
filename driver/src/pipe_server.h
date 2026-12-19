#pragma once

#include <windows.h>

#include <atomic>
#include <string>
#include <thread>

namespace oto {
struct PipeSession {
    bool helloDone = false;
};

class PipeHandler {
public:
    virtual ~PipeHandler() = default;
    virtual std::string HandleLine(const std::string& line, PipeSession& session, bool& closeAfter) = 0;
    virtual void OnTick() = 0;
};

class PipeServer {
public:
    explicit PipeServer(PipeHandler& handler);
    ~PipeServer();

    void Start();
    void Stop();

private:
    void Run();
    void Serve(HANDLE pipe);
    bool WriteLine(HANDLE pipe, const std::string& line);
    bool WaitFor(HANDLE event);

    PipeHandler& handler_;
    HANDLE stopEvent_ = nullptr;
    HANDLE ioEvent_ = nullptr;
    std::thread thread_;
};

} // namespace oto
