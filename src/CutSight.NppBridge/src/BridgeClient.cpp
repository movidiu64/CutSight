// CutSight Notepad++ bridge - pipe client.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include "BridgeClient.h"

#include <algorithm>

namespace cutsight {

namespace {
constexpr DWORD kReconnectDelayMs = 1000;
constexpr DWORD kReadBufferSize = 64 * 1024;
// A write the viewer does not take within this time is given up (a hung viewer must not hang Notepad++).
constexpr DWORD kWriteTimeoutMs = 5000;
}  // namespace

BridgeClient::~BridgeClient() { Stop(); }

void BridgeClient::Start(std::wstring pipePath, LineHandler onLine, StateHandler onState) {
    if (worker_.joinable()) return;
    pipePath_ = std::move(pipePath);
    onLine_ = std::move(onLine);
    onState_ = std::move(onState);
    stopEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    worker_ = std::thread([this] { Run(); });
}

void BridgeClient::Stop() {
    if (!worker_.joinable()) return;
    SetEvent(stopEvent_);
    worker_.join();
    CloseHandle(stopEvent_);
    stopEvent_ = nullptr;
}

bool BridgeClient::Send(const std::string& line) {
    std::lock_guard<std::mutex> lock(writeMutex_);
    if (pipe_ == INVALID_HANDLE_VALUE) return false;

    std::string data = line;
    data.push_back('\n');

    OVERLAPPED ov{};
    ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!ov.hEvent) return false;

    bool ok = true;
    size_t offset = 0;
    while (ok && offset < data.size()) {
        DWORD chunk = static_cast<DWORD>(std::min<size_t>(data.size() - offset, 1u << 20));
        DWORD written = 0;
        ResetEvent(ov.hEvent);
        if (!WriteFile(pipe_, data.data() + offset, chunk, nullptr, &ov) && GetLastError() != ERROR_IO_PENDING) {
            ok = false;
            break;
        }
        if (WaitForSingleObject(ov.hEvent, kWriteTimeoutMs) != WAIT_OBJECT_0) {
            // Half a message is in the pipe: the stream is broken. Cancel everything on the handle,
            // the read loop ends with it and the client connects again from a clean state.
            CancelIoEx(pipe_, nullptr);
            GetOverlappedResult(pipe_, &ov, &written, TRUE);
            ok = false;
            break;
        }
        if (!GetOverlappedResult(pipe_, &ov, &written, FALSE)) {
            ok = false;
            break;
        }
        offset += written;
    }
    CloseHandle(ov.hEvent);
    return ok;
}

void BridgeClient::Run() {
    while (WaitForSingleObject(stopEvent_, 0) != WAIT_OBJECT_0) {
        HANDLE pipe = CreateFileW(pipePath_.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                                  FILE_FLAG_OVERLAPPED, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) {
            // Viewer not running (ERROR_FILE_NOT_FOUND) or busy with another editor (ERROR_PIPE_BUSY).
            WaitForSingleObject(stopEvent_, kReconnectDelayMs);
            continue;
        }

        {
            std::lock_guard<std::mutex> lock(writeMutex_);
            pipe_ = pipe;
        }
        connected_ = true;
        if (onState_) onState_(true);

        ReadLoop(pipe);

        {
            std::lock_guard<std::mutex> lock(writeMutex_);
            CloseHandle(pipe_);
            pipe_ = INVALID_HANDLE_VALUE;
        }
        connected_ = false;
        if (onState_) onState_(false);
    }
}

void BridgeClient::ReadLoop(HANDLE pipe) {
    std::string pending;
    std::string buffer(kReadBufferSize, '\0');
    OVERLAPPED ov{};
    ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!ov.hEvent) return;

    for (;;) {
        ResetEvent(ov.hEvent);
        DWORD read = 0;
        if (!ReadFile(pipe, buffer.data(), kReadBufferSize, nullptr, &ov)) {
            DWORD error = GetLastError();
            if (error != ERROR_IO_PENDING && error != ERROR_MORE_DATA) break;
            HANDLE waits[2] = {ov.hEvent, stopEvent_};
            DWORD which = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
            if (which != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &ov);
                GetOverlappedResult(pipe, &ov, &read, TRUE);
                break;
            }
        }
        if (!GetOverlappedResult(pipe, &ov, &read, FALSE) && GetLastError() != ERROR_MORE_DATA) break;
        if (read == 0) continue;

        pending.append(buffer.data(), read);
        size_t newline;
        while ((newline = pending.find('\n')) != std::string::npos) {
            std::string line = pending.substr(0, newline);
            pending.erase(0, newline + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            if (!line.empty() && onLine_) onLine_(line);
        }
    }
    CloseHandle(ov.hEvent);
}

}  // namespace cutsight
