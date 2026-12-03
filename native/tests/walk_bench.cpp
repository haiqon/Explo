// Explo, MIT License. See LICENSE.
// Measures ways to list a tree, separately from the engine: how a folder is opened, how it is read, and how many
// threads walk. Only listings are read; nothing is written.
//   walk_bench.exe <folder> <handle|find|rel|id|sweep|psweep> <threads> [read buffer in KB, default 256]
// handle = CreateFileW(full path) + GetFileInformationByHandleEx(FileFullDirectoryInfo): what ScanWalk does
// find   = FindFirstFileExW(FindExInfoBasic, FIND_FIRST_EX_LARGE_FETCH)
// rel    = NtOpenFile relative to the parent's handle + FileFullDirectoryInfo
// id     = OpenFileById with the id from the parent's FileIdBothDirectoryInfo records (NTFS)
// sweep  = id, and folders are taken in the order of their MFT records instead of newest first
// psweep = the same order, opened by full path
#include <windows.h>
#include <winternl.h>
#include <algorithm>
#include <condition_variable>
#include <cstdio>
#include <deque>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

static double Now() {
    static LARGE_INTEGER f = [] { LARGE_INTEGER x; QueryPerformanceFrequency(&x); return x; }();
    LARGE_INTEGER c; QueryPerformanceCounter(&c);
    return (double)c.QuadPart / f.QuadPart;
}
typedef NTSTATUS(NTAPI* NtOpenFileFn)(PHANDLE, ACCESS_MASK, POBJECT_ATTRIBUTES, PIO_STATUS_BLOCK, ULONG, ULONG);

struct Dir { HANDLE h = INVALID_HANDLE_VALUE; ~Dir() { if (h != INVALID_HANDLE_VALUE) CloseHandle(h); } };
struct Job { std::wstring path, name; std::shared_ptr<Dir> parent; LONGLONG id = 0; };
struct Sum { double open = 0, list = 0, rest = 0, wait = 0; uint64_t files = 0, dirs = 0, bytes = 0, denied = 0, links = 0; };

int wmain(int argc, wchar_t** argv) {
    if (argc < 4) { fwprintf(stderr, L"usage: walk_bench <folder> <handle|find|rel|id|sweep|psweep> <threads> [KB]\n"); return 2; }
    std::wstring root = argv[1], mode = argv[2];
    unsigned threads = (unsigned)std::max(1, _wtoi(argv[3]));
    DWORD cap = (argc > 4 ? _wtoi(argv[4]) : 256) * 1024;
    const DWORD share = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
    auto ntOpen = (NtOpenFileFn)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtOpenFile");
    if (root.size() > 3 && root.back() == L'\\') root.pop_back();
    std::mutex mu;
    std::condition_variable cv;
    std::deque<Job> q;
    bool sweep = mode == L"sweep" || mode == L"psweep", byId = mode == L"id" || mode == L"sweep", ids = byId || sweep;
    std::multimap<LONGLONG, Job> order;
    LONGLONG at = 0;
    auto empty = [&] { return q.empty() && order.empty(); };
    size_t active = 0;
    bool done = false;
    q.push_back({root, L"", nullptr});
    HANDLE vol = CreateFileW((root.substr(0, 2) + L"\\").c_str(), FILE_READ_ATTRIBUTES, share, nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    std::vector<Sum> sums(threads);
    std::map<DWORD, int> errors;   // why a list ended early, other than its end
    auto work = [&](unsigned t) {
        Sum s;
        std::vector<Job> out;
        auto* buf = (uint8_t*)VirtualAlloc(nullptr, cap, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        for (;;) {
            double a = Now();
            Job j;
            {
                std::unique_lock<std::mutex> lk(mu);
                cv.wait(lk, [&] { return !empty() || done; });
                if (empty()) break;
                if (!order.empty()) {
                    auto it = order.lower_bound(at);
                    if (it == order.end()) it = order.begin();
                    at = it->first; j = std::move(it->second); order.erase(it);
                } else { j = std::move(q.front()); q.pop_front(); }
                active++;
            }
            double b = Now();
            s.wait += b - a;
            std::wstring full = L"\\\\?\\" + j.path;
            if (full.back() == L':') full += L'\\';
            double listT = 0, openT = 0;
            auto add = [&](const wchar_t* nm, uint32_t nl, DWORD at, DWORD tag, uint64_t size, const std::shared_ptr<Dir>& self, LONGLONG id = 0) {
                if ((nl == 1 && nm[0] == L'.') || (nl == 2 && nm[0] == L'.' && nm[1] == L'.')) return;
                if (!(at & FILE_ATTRIBUTE_DIRECTORY)) { s.files++; s.bytes += size; return; }
                s.dirs++;
                if ((at & FILE_ATTRIBUTE_REPARSE_POINT) && (tag == IO_REPARSE_TAG_MOUNT_POINT || tag == IO_REPARSE_TAG_SYMLINK || tag == 0x80000018 || tag == 0x90001018)) { s.links++; return; }
                Job n;
                n.name.assign(nm, nl);
                n.path = j.path;
                if (n.path.back() != L'\\') n.path += L'\\';
                n.path.append(nm, nl);
                n.parent = self;
                n.id = id;
                out.push_back(std::move(n));
            };
            if (mode == L"find") {
                WIN32_FIND_DATAW fd;
                std::wstring pat = full;
                if (pat.back() != L'\\') pat += L'\\';
                pat += L'*';
                HANDLE h = FindFirstFileExW(pat.c_str(), FindExInfoBasic, &fd, FindExSearchNameMatch, nullptr, FIND_FIRST_EX_LARGE_FETCH);
                openT = Now() - b;   // opens and reads the first batch
                if (h == INVALID_HANDLE_VALUE) s.denied++;
                else {
                    do add(fd.cFileName, (uint32_t)wcslen(fd.cFileName), fd.dwFileAttributes, fd.dwReserved0, ((uint64_t)fd.nFileSizeHigh << 32) | fd.nFileSizeLow, nullptr);
                    while (FindNextFileW(h, &fd));
                    FindClose(h);
                }
            } else {
                auto d = std::make_shared<Dir>();
                if (mode == L"rel" && j.parent) {
                    UNICODE_STRING u{(USHORT)(j.name.size() * 2), (USHORT)(j.name.size() * 2), j.name.data()};
                    OBJECT_ATTRIBUTES oa;
                    InitializeObjectAttributes(&oa, &u, OBJ_CASE_INSENSITIVE, j.parent->h, nullptr);
                    IO_STATUS_BLOCK io{};
                    // FILE_DIRECTORY_FILE | FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_FOR_BACKUP_INTENT
                    if (ntOpen(&d->h, FILE_LIST_DIRECTORY | SYNCHRONIZE, &oa, &io, share, 0x1 | 0x20 | 0x4000) < 0) d->h = INVALID_HANDLE_VALUE;
                } else if (byId && j.id) {
                    FILE_ID_DESCRIPTOR fid{}; fid.dwSize = sizeof fid; fid.Type = FileIdType; fid.FileId.QuadPart = j.id;
                    d->h = OpenFileById(vol, &fid, FILE_LIST_DIRECTORY, share, nullptr, FILE_FLAG_BACKUP_SEMANTICS);
                } else d->h = CreateFileW(full.c_str(), FILE_LIST_DIRECTORY, share, nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr);
                openT = Now() - b;
                if (d->h == INVALID_HANDLE_VALUE) s.denied++;
                else if (ids) {
                    for (bool first = true;; first = false) {
                        double x = Now();
                        BOOL ok = GetFileInformationByHandleEx(d->h, first ? FileIdBothDirectoryRestartInfo : FileIdBothDirectoryInfo, buf, cap);
                        listT += Now() - x;
                        if (!ok) { DWORD why = GetLastError(); if (why != ERROR_NO_MORE_FILES) { std::lock_guard<std::mutex> lk(mu); if (errors[why]++ == 0) wprintf(L"list error %lu at %ls\n", why, j.path.c_str()); } break; }
                        for (auto* e = (FILE_ID_BOTH_DIR_INFO*)buf;; e = (FILE_ID_BOTH_DIR_INFO*)((uint8_t*)e + e->NextEntryOffset)) {
                            add(e->FileName, e->FileNameLength / 2, e->FileAttributes, e->EaSize, (uint64_t)e->EndOfFile.QuadPart, nullptr, e->FileId.QuadPart);
                            if (!e->NextEntryOffset) break;
                        }
                    }
                } else {
                    std::shared_ptr<Dir> keep = mode == L"rel" ? d : nullptr;
                    for (bool first = true;; first = false) {
                        double x = Now();
                        BOOL ok = GetFileInformationByHandleEx(d->h, first ? FileFullDirectoryRestartInfo : FileFullDirectoryInfo, buf, cap);
                        listT += Now() - x;
                        if (!ok) { DWORD why = GetLastError(); if (why != ERROR_NO_MORE_FILES) { std::lock_guard<std::mutex> lk(mu); if (errors[why]++ == 0) wprintf(L"list error %lu at %ls\n", why, j.path.c_str()); } break; }
                        for (auto* e = (FILE_FULL_DIR_INFO*)buf;; e = (FILE_FULL_DIR_INFO*)((uint8_t*)e + e->NextEntryOffset)) {
                            add(e->FileName, e->FileNameLength / 2, e->FileAttributes, e->EaSize, (uint64_t)e->EndOfFile.QuadPart, keep);
                            if (!e->NextEntryOffset) break;
                        }
                    }
                }
            }
            j.parent.reset();
            s.open += openT; s.list += listT;
            bool end;
            size_t made = out.size();
            {
                std::lock_guard<std::mutex> lk(mu);
                for (auto it = out.rbegin(); it != out.rend(); ++it) { if (sweep) { LONGLONG k = it->id & 0xFFFFFFFFFFFF; order.emplace(k, std::move(*it)); } else q.push_front(std::move(*it)); }
                active--;
                if (empty() && !active) done = true;
                end = done;
            }
            if (made > 1 || end) cv.notify_all();
            out.clear();
            s.rest += Now() - b - openT - listT;
        }
        VirtualFree(buf, 0, MEM_RELEASE);
        sums[t] = s;
    };
    double t0 = Now();
    std::vector<std::thread> ws;
    for (unsigned t = 0; t < threads; t++) ws.emplace_back(work, t);
    for (auto& w : ws) w.join();
    double wall = Now() - t0;
    Sum s;
    for (auto& x : sums) {
        s.open += x.open; s.list += x.list; s.rest += x.rest; s.wait += x.wait;
        s.files += x.files; s.dirs += x.dirs; s.bytes += x.bytes; s.denied += x.denied; s.links += x.links;
    }
    for (auto& x : errors) wprintf(L"list errors %lu: %d\n", x.first, x.second);
    FILETIME c, e, k, u;
    GetProcessTimes(GetCurrentProcess(), &c, &e, &k, &u);
    auto sec = [](FILETIME f) { return (((uint64_t)f.dwHighDateTime << 32) | f.dwLowDateTime) / 1e7; };
    wprintf(L"%-6ls t=%-2u %6.1f s | thread-s: open %.1f list %.1f rest %.1f wait %.1f | cpu kernel %.1f user %.1f | files %llu dirs %llu denied %llu links %llu bytes %llu\n",
            mode.c_str(), threads, wall, s.open, s.list, s.rest, s.wait, sec(k), sec(u), s.files, s.dirs, s.denied, s.links, s.bytes);
    return 0;
}
