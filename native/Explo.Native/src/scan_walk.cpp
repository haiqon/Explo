// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/scan_walk.cpp
//   Copyright (c) 2026 So2K, MIT License.
// Parallel directory walker (no admin needed, any file system).
// Each worker enumerates whole directories with large FileFullDirectoryInfo batches.
#include "live.h"
#include <condition_variable>
#include <deque>

namespace explo {

namespace {
struct Job { uint32_t gid; uint32_t dir; std::wstring path; };

// Explo: a folder of a Windows container's layer (Windows Sandbox) that stands for one of the running Windows: the same
// files once more, without data of their own. Windows also keeps a kernel handle open for every such folder that was
// listed, until the next start (seen on 11 26300: about 95,000 a scan, and 10 GB of pool after two dozen of them).
bool ContainerPlaceholder(DWORD tag) { return tag == 0x80000018 /* WCI */ || tag == 0x90001018 /* WCI_1 */; }

// Explo: the device or the network connection went away, as opposed to one folder that cannot be read.
bool DeviceGone(DWORD e) {
    switch (e) {
        case ERROR_NOT_READY: case ERROR_DEVICE_NOT_CONNECTED: case ERROR_NO_SUCH_DEVICE: case ERROR_DEV_NOT_EXIST:
        case ERROR_BAD_NETPATH: case ERROR_NETNAME_DELETED: case ERROR_UNEXP_NET_ERR: case ERROR_NO_MEDIA_IN_DRIVE:
        case ERROR_DEVICE_REMOVED: case ERROR_NETWORK_UNREACHABLE: case ERROR_HOST_UNREACHABLE: case ERROR_FILE_INVALID:
            return true;
    }
    return false;
}
}

bool ScanWalk(const std::wstring& rootIn, VolScan& out, ScanProgress* progress, unsigned threads) {
    double t0 = NowSec();
    if (threads == 0) threads = std::min(32u, std::max(4u, std::thread::hardware_concurrency()));
    threads = std::min(threads, 32u);
    std::wstring root = rootIn;
    if (root.size() > 3 && root.back() == L'\\') root.pop_back();
    // Explo: what is found so far, for the map shown while the scan runs.
    std::unique_ptr<LiveTree> live;
    if (progress && progress->partial) live = std::make_unique<LiveTree>(threads);
    if (live) live->AddDir(0, NONE, root.data(), (uint32_t)root.size());
    std::atomic<uint32_t> denied{0};
    std::atomic<DWORD> gone{0};
    const std::wstring probe = root.size() == 2 && root[1] == L':' ? root + L'\\' : root;
    auto unreachable = [&] { return GetFileAttributesW(probe.c_str()) == INVALID_FILE_ATTRIBUTES; };
    std::atomic<uint64_t> openT{0}, listT{0}, recordT{0}, waitT{0};
    auto tick = [] { LARGE_INTEGER c; QueryPerformanceCounter(&c); return (uint64_t)c.QuadPart; };

    struct Local { std::vector<Node> nodes; std::vector<wchar_t> names; };
    std::vector<Local> loc(threads);
    auto gid = [](unsigned tid, size_t local) { return (uint32_t)((tid << 27) | (uint32_t)local); };

    // root node owned by thread 0
    {
        Node r{};
        r.parent = NONE; r.flags = NF_LIVE | NF_DIR | NF_VOLROOT; r.ext = NONE;
        r.nameOff = 0; r.nameLen = (uint16_t)root.size();
        loc[0].names.assign(root.begin(), root.end());
        loc[0].nodes.push_back(r);
    }

    std::mutex mu;
    std::condition_variable cv;
    std::deque<Job> q;
    size_t active = 0;
    bool done = false;
    q.push_back({gid(0, 0), 0, root});

    auto worker = [&](unsigned tid) {
        const DWORD BUF = 256 * 1024;
        uint8_t* buf = (uint8_t*)VirtualAlloc(nullptr, BUF, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        Local& L = loc[tid];
        std::vector<Job> newJobs;
        uint64_t myOpen = 0, myList = 0, myAll = 0, myWait = 0;
        for (;;) {
            uint64_t t0 = tick();
            Job job;
            {
                std::unique_lock<std::mutex> lk(mu);
                cv.wait(lk, [&] { return !q.empty() || done; });
                if (q.empty()) break;
                job = std::move(q.front()); q.pop_front();
                active++;
            }
            uint64_t t1 = tick(), listed = 0;
            std::wstring lp = job.path;
            std::wstring open = (lp.size() >= 2 && lp[0] == L'\\' && lp[1] == L'\\') ? lp : L"\\\\?\\" + lp;
            if (open.size() == 6 && open[5] == L':') open += L'\\';  // "\\?\C:" -> "\\?\C:\"
            HANDLE h = CreateFileW(open.c_str(), FILE_LIST_DIRECTORY, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                   nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr);
            DWORD why = h == INVALID_HANDLE_VALUE ? GetLastError() : 0;
            uint64_t t2 = tick();
            uint64_t cnt = 0, bytes = 0;
            if (h != INVALID_HANDLE_VALUE) {
                bool first = true;
                for (;;) {
                    uint64_t t3 = tick();
                    BOOL ok = GetFileInformationByHandleEx(h, first ? FileFullDirectoryRestartInfo : FileFullDirectoryInfo, buf, BUF);
                    if (!ok) { why = GetLastError(); if (why == ERROR_NO_MORE_FILES || (first && why == ERROR_FILE_NOT_FOUND)) why = 0; }
                    listed += tick() - t3;
                    first = false;
                    if (!ok || (progress && progress->Cancelled())) break;
                    auto* e = (FILE_FULL_DIR_INFO*)buf;
                    for (;;) {
                        uint32_t nl = e->FileNameLength / 2;
                        const wchar_t* nm = e->FileName;
                        bool dot = (nl == 1 && nm[0] == L'.') || (nl == 2 && nm[0] == L'.' && nm[1] == L'.');
                        if (!dot) {
                            Node n{};
                            n.parent = job.gid;
                            n.ext = NONE;
                            n.nameOff = (uint32_t)L.names.size();
                            n.nameLen = (uint16_t)std::min<uint32_t>(nl, 65535);
                            L.names.insert(L.names.end(), nm, nm + n.nameLen);
                            DWORD a = e->FileAttributes;
                            uint16_t f = NF_LIVE;
                            if (a & FILE_ATTRIBUTE_DIRECTORY) f |= NF_DIR;
                            if (a & FILE_ATTRIBUTE_HIDDEN) f |= NF_HIDDEN;
                            if (a & FILE_ATTRIBUTE_SYSTEM) f |= NF_SYSTEM;
                            if (a & FILE_ATTRIBUTE_READONLY) f |= NF_READONLY;
                            if (a & FILE_ATTRIBUTE_COMPRESSED) f |= NF_COMPRESSED;
                            if (a & FILE_ATTRIBUTE_SPARSE_FILE) f |= NF_SPARSE;
                            if (a & FILE_ATTRIBUTE_REPARSE_POINT) f |= NF_REPARSE;
                            n.flags = f;
                            n.mtime = FileTimeToUnix((uint64_t)e->LastWriteTime.QuadPart);
                            if (!(f & NF_DIR)) {
                                n.size = (uint64_t)e->EndOfFile.QuadPart;
                                n.alloc = (uint64_t)e->AllocationSize.QuadPart;
                                bytes += n.size;
                                if (live && job.dir != NONE && live->Large(tid, n.size)) live->AddFile(tid, job.dir, n.size, nm, n.nameLen);
                            }
                            uint32_t me = gid(tid, L.nodes.size());
                            L.nodes.push_back(n);
                            // Descend into cloud/placeholder reparse folders, never into what stands for another place: a
                            // junction, a symlink (Windows or WSL) or another name surrogate would count twice or loop.
                            bool link = (f & NF_REPARSE) && (IsReparseTagNameSurrogate(e->EaSize) || ContainerPlaceholder(e->EaSize));
                            if ((f & NF_DIR) && !link) {
                                std::wstring cp = lp;
                                if (cp.back() != L'\\') cp += L'\\';
                                cp.append(nm, nl);
                                uint32_t ld = live && job.dir != NONE ? live->AddDir(tid, job.dir, nm, n.nameLen) : NONE;
                                newJobs.push_back({me, ld, std::move(cp)});
                            }
                            cnt++;
                        }
                        if (!e->NextEntryOffset) break;
                        e = (FILE_FULL_DIR_INFO*)((uint8_t*)e + e->NextEntryOffset);
                    }
                }
                CloseHandle(h);
            }
            // Gone between its parent's listing and now is no loss of access; a device that is gone ends the scan.
            if (why && DeviceGone(why) && unreachable()) { DWORD none = 0; gone.compare_exchange_strong(none, why); }
            else if (why && why != ERROR_FILE_NOT_FOUND && why != ERROR_PATH_NOT_FOUND) denied.fetch_add(1);
            if (live && job.dir != NONE) live->AddBytes(job.dir, bytes);
            if (progress && cnt) progress->Add(cnt);
            bool stop = gone.load(std::memory_order_relaxed) || (progress && progress->Cancelled());
            {
                std::lock_guard<std::mutex> lk(mu);
                // depth-first-ish: newest jobs at the front keeps paths short-lived
                if (stop) q.clear();   // Explo: cancelled or the device is gone: nothing more is opened
                else for (auto it = newJobs.rbegin(); it != newJobs.rend(); ++it) q.push_front(std::move(*it));
                active--;
                if (q.empty() && active == 0) done = true;
            }
            if (!newJobs.empty() || done) cv.notify_all();
            newJobs.clear();
            uint64_t t4 = tick();
            myWait += t1 - t0; myOpen += t2 - t1; myList += listed; myAll += t4 - t1;
        }
        openT += myOpen; listT += myList; recordT += myAll - myOpen - myList; waitT += myWait;
        VirtualFree(buf, 0, MEM_RELEASE);
    };
    std::vector<std::thread> ws;
    for (unsigned t = 0; t < threads; t++) ws.emplace_back(worker, t);
    std::mutex pmu;
    std::condition_variable pcv;
    bool over = false;
    std::thread teller;
    if (live) teller = std::thread([&] {
        PartialScan p;
        double every = 0.5;
        for (std::unique_lock<std::mutex> lk(pmu);;) {
            if (pcv.wait_for(lk, std::chrono::duration<double>(every), [&] { return over; })) return;
            lk.unlock();
            double a = NowSec();
            live->Snapshot(p);
            p.items = progress->items.load();
            if (p.nodes.size() > 1) progress->partial(p, progress->partialUser);
            every = std::max(1.5, (NowSec() - a) * 20);   // never more than a twentieth of the time
            lk.lock();
        }
    });
    for (auto& w : ws) w.join();
    { std::lock_guard<std::mutex> lk(pmu); over = true; }
    pcv.notify_all();
    if (teller.joinable()) teller.join();
    live.reset();
    if (gone.load()) { out.lost = gone.load(); return false; }
    // Every folder of a drive that was pulled out may also just be "not found".
    if (!(progress && progress->Cancelled())) {
        if (unreachable()) { out.lost = GetLastError(); return false; }
    }
    LARGE_INTEGER fq; QueryPerformanceFrequency(&fq);
    out.denied = denied; out.threads = threads;
    out.openSec = (double)openT / fq.QuadPart; out.listSec = (double)listT / fq.QuadPart;
    out.recordSec = (double)recordT / fq.QuadPart; out.waitSec = (double)waitT / fq.QuadPart;
    out.walkWall = NowSec() - t0;

    // Flatten thread-local arrays into one.
    std::vector<uint32_t> nodeOff(threads + 1, 0), nameOff(threads + 1, 0);
    for (unsigned t = 0; t < threads; t++) {
        nodeOff[t + 1] = nodeOff[t] + (uint32_t)loc[t].nodes.size();
        nameOff[t + 1] = nameOff[t] + (uint32_t)loc[t].names.size();
    }
    out.nodes.resize(nodeOff[threads]);
    out.names.resize(nameOff[threads]);
    ParallelFor(threads, [&](size_t t) {
        Node* dst = out.nodes.data() + nodeOff[t];
        auto& L = loc[t];
        for (size_t i = 0; i < L.nodes.size(); i++) {
            Node n = L.nodes[i];
            if (n.parent != NONE) n.parent = nodeOff[n.parent >> 27] + (n.parent & ((1u << 27) - 1));
            n.nameOff += nameOff[t];
            dst[i] = n;
        }
        if (!L.names.empty()) memcpy(out.names.data() + nameOff[t], L.names.data(), L.names.size() * 2);
        std::vector<Node>().swap(L.nodes);
        std::vector<wchar_t>().swap(L.names);
    });
    out.rootIdx = 0;
    out.mft = false;
    out.seconds = NowSec() - t0;
    return true;
}

}  // namespace explo
