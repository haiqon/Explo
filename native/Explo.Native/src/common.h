// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/common.h
//   Copyright (c) 2026 So2K, MIT License.
#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdint>
#include <cstring>
#include <vector>
#include <string>
#include <atomic>
#include <thread>
#include <mutex>
#include <functional>
#include <algorithm>

namespace explo {

// Node flags
enum : uint16_t {
    NF_DIR = 1,
    NF_LIVE = 2,
    NF_DELETED = 4,
    NF_HIDDEN = 8,
    NF_SYSTEM = 16,
    NF_COMPRESSED = 32,
    NF_REPARSE = 64,
    NF_VOLROOT = 128,
    NF_READONLY = 256,
    NF_SPARSE = 512,
    NF_PENDING = 1024,   // being deleted
};

static const uint32_t NONE = 0xFFFFFFFFu;

// Upstream engine version this port is based on (was WT_VERSION in WarpTree).
#define EXPLO_ENGINE_UPSTREAM_VERSION "0.3.0"

#pragma pack(push, 4)
struct Node {
    uint32_t parent;
    uint32_t first;    // index of first child in Model::kids
    uint32_t count;    // number of children
    uint32_t nameOff;  // offset into names pool (wchar_t)
    uint16_t nameLen;
    uint16_t flags;
    uint32_t ext;      // extension id (files), NONE for dirs
    uint64_t size;     // logical size (subtree for dirs)
    uint64_t alloc;    // allocated size (subtree for dirs)
    uint32_t mtime;    // unix seconds (max of subtree for dirs)
    uint32_t files;    // files in subtree (1 for a file)
    uint32_t folders;  // folders in subtree (excluding self)
};
#pragma pack(pop)
static_assert(sizeof(Node) == 52, "node size");

// Explo: engine-local replacement for the bare std::atomic<uint64_t> progress counter that
// WarpTree's app.cpp polled from its UI timer. It counts items, forwards the count to an optional
// callback (throttled, never re-entered concurrently) and carries a cancellation flag that the
// scanners check between directories / MFT chunks.
struct PartialScan;
struct ScanProgress {
    // Explo: what a walk has found so far, every second or two, from one thread of its own; null: not wanted.
    void (*partial)(const PartialScan& p, void* user) = nullptr;
    void* partialUser = nullptr;
    typedef int32_t (*Callback)(uint64_t items, void* user);
    std::atomic<uint64_t> items{0};
    std::atomic<bool> cancel{false};
    DWORD lost = 0;            // Explo: set when a walk ended because the device went away
    Callback cb = nullptr;
    void* user = nullptr;
    std::atomic<uint64_t> lastTick{0};
    std::mutex cbMu;

    void Reset() { items.store(0); }
    bool Cancelled() const { return cancel.load(std::memory_order_relaxed); }
    void Add(uint64_t n) {
        uint64_t v = items.fetch_add(n, std::memory_order_relaxed) + n;
        if (!cb || Cancelled()) return;
        uint64_t now = GetTickCount64(), last = lastTick.load(std::memory_order_relaxed);
        if (last != 0 && now - last < 50) return;               // at most ~20 calls per second
        if (!lastTick.compare_exchange_strong(last, now)) return;
        std::unique_lock<std::mutex> lk(cbMu, std::try_to_lock);  // never two callbacks at once
        if (!lk.owns_lock()) return;
        if (cb(v, user) != 0) cancel.store(true);
    }
};

// Result of scanning one volume or folder.
struct VolScan {
    std::wstring root;        // "D:\" or "C:\Some\Folder"
    std::wstring label, fs;
    std::vector<Node> nodes;  // parent indices are local; children not built
    std::vector<wchar_t> names;
    uint32_t rootIdx = 0;
    bool mft = false;
    double seconds = 0;
    uint64_t total = 0, freeBytes = 0;
    uint64_t bytesRead = 0;
    double ioSec = 0, parseSec = 0, readWall = 0; unsigned threads = 0; size_t links = 0; bool viaDisk = false, viaRecords = false; uint64_t skippedBytes = 0;
    std::wstring error;
    // Explo: the walk: folders that could not be read, why it ended early (a Win32 error: the device is gone), and
    // where the time went (summed over its threads, except walkWall).
    uint32_t denied = 0;
    DWORD lost = 0;
    double openSec = 0, listSec = 0, recordSec = 0, waitSec = 0, walkWall = 0;
};

inline uint32_t FileTimeToUnix(uint64_t ft) {
    if (ft < 116444736000000000ull) return 0;
    uint64_t s = (ft - 116444736000000000ull) / 10000000ull;
    return s > 0xFFFFFFFFull ? 0xFFFFFFFFu : (uint32_t)s;
}

// Explo: inverse of FileTimeToUnix (second precision), used by the C API.
inline int64_t UnixToFileTime(uint32_t s) {
    return s == 0 ? 0 : (int64_t)((uint64_t)s * 10000000ull + 116444736000000000ull);
}

inline double NowSec() {
    static LARGE_INTEGER f = [] { LARGE_INTEGER x; QueryPerformanceFrequency(&x); return x; }();
    LARGE_INTEGER c; QueryPerformanceCounter(&c);
    return (double)c.QuadPart / (double)f.QuadPart;
}

// Run fn(i) for i in [0,n) across worker threads.
inline void ParallelFor(size_t n, const std::function<void(size_t)>& fn, unsigned threads = 0) {
    if (threads == 0) threads = std::max(1u, std::thread::hardware_concurrency());
    if (n == 0) return;
    if (n == 1 || threads == 1) { for (size_t i = 0; i < n; i++) fn(i); return; }
    std::atomic<size_t> next{0};
    unsigned t = (unsigned)std::min<size_t>(threads, n);
    std::vector<std::thread> ws;
    ws.reserve(t);
    for (unsigned k = 0; k < t; k++)
        ws.emplace_back([&] { size_t i; while ((i = next.fetch_add(1)) < n) fn(i); });
    for (auto& w : ws) w.join();
}

bool IsElevated();
bool ScanVolumeMft(wchar_t letter, VolScan& out, ScanProgress* progress, std::wstring& err);
bool ScanWalk(const std::wstring& root, VolScan& out, ScanProgress* progress, unsigned threads = 0);
std::wstring FormatSize(uint64_t v);
std::wstring FormatCount(uint64_t v);

}  // namespace explo
