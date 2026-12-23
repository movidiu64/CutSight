// CutSight Notepad++ bridge - pipe client.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#pragma once

#include <windows.h>

#include <atomic>
#include <functional>
#include <mutex>
#include <string>
#include <thread>

namespace cutsight {

// Connects to the CutSight viewer's named pipe and keeps reconnecting while running.
// Reads newline-delimited messages on a worker thread; writes from any thread.
// The handle is opened for overlapped I/O, so a pending read never blocks a write.
class BridgeClient {
public:
    using LineHandler = std::function<void(const std::string&)>;
    using StateHandler = std::function<void(bool connected)>;

    BridgeClient() = default;
    ~BridgeClient();
    BridgeClient(const BridgeClient&) = delete;
    BridgeClient& operator=(const BridgeClient&) = delete;

    // onLine and onState are called on the worker thread.
    void Start(std::wstring pipePath, LineHandler onLine, StateHandler onState);
    void Stop();

    bool IsConnected() const { return connected_.load(); }

    // Sends one message; a newline is appended. Returns false when not connected.
    bool Send(const std::string& line);

private:
    void Run();
    void ReadLoop(HANDLE pipe);

    std::wstring pipePath_;
    LineHandler onLine_;
    StateHandler onState_;
    std::thread worker_;
    HANDLE stopEvent_ = nullptr;
    std::mutex writeMutex_;
    HANDLE pipe_ = INVALID_HANDLE_VALUE;  // guarded by writeMutex_
    std::atomic<bool> connected_{false};
};

}  // namespace cutsight
