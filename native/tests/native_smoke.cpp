// Explo, MIT License. See LICENSE.
// Console smoke test for Explo.Native.
//   native_smoke.exe <folder> [walk|auto|mft|cancel] [query]
// walk (default) = EXPLO_SCAN_WALK_ONLY, auto = EXPLO_SCAN_AUTO,
// mft = EXPLO_SCAN_MFT_ONLY (fails with the reason instead of walking),
// cancel = walk with a progress callback that cancels on its first call (expects error 1223).
#include "explo_native.h"
#include <cstdio>
#include <cwchar>
#include <string>
#include <vector>
#include <algorithm>
#include <atomic>
#include <chrono>

static std::atomic<uint64_t> g_calls{0}, g_last{0};

static int32_t OnProgress(uint64_t items, void* user) {
    g_calls++;
    g_last = items;
    return user ? 1 : 0;   // non-NULL user = cancel
}

static std::wstring Name(const ExploIndex* ix, uint32_t id) {
    int32_t n = explo_name(ix, id, nullptr, 0);
    std::wstring s(n + 1, L'\0');
    explo_name(ix, id, s.data(), n + 1);
    s.resize(n);
    return s;
}

static std::wstring PathOf(const ExploIndex* ix, uint32_t id) {
    int32_t n = explo_path(ix, id, nullptr, 0);
    std::wstring s(n + 1, L'\0');
    explo_path(ix, id, s.data(), n + 1);
    s.resize(n);
    return s;
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 2) { fwprintf(stderr, L"usage: native_smoke <folder> [walk|auto|mft|cancel] [query]\n"); return 2; }
    std::wstring mode = argc > 2 ? argv[2] : L"walk";
    const wchar_t* query = argc > 3 ? argv[3] : L"*.cpp";
    int32_t flags = mode == L"auto" ? EXPLO_SCAN_AUTO : mode == L"mft" ? EXPLO_SCAN_MFT_ONLY : EXPLO_SCAN_WALK_ONLY;
    bool cancel = mode == L"cancel";

    wprintf(L"api version : %d\n", explo_api_version());
    wprintf(L"root        : %ls\n", argv[1]);
    wprintf(L"mode        : %ls\n", mode.c_str());
    int32_t err = 0;
    auto t0 = std::chrono::steady_clock::now();
    ExploIndex* ix = explo_scan(argv[1], flags, OnProgress, cancel ? (void*)1 : nullptr, &err);
    double ms = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t0).count();
    wprintf(L"scan        : %hs, error=%d, %.1f ms, progress calls=%llu, last=%llu\n", ix ? "ok" : "FAILED", err, ms,
            (unsigned long long)g_calls.load(), (unsigned long long)g_last.load());
    if (!ix) { wchar_t nb[512]; explo_last_note(nb, 512); wprintf(L"note        : %ls\n", nb[0] ? nb : L"(none)"); }
    if (cancel) {
        bool pass = !ix && err == 1223;
        wprintf(L"cancel test : %ls\n", pass ? L"PASS (ERROR_CANCELLED)" : L"FAIL");
        explo_free(ix);
        return pass ? 0 : 1;
    }
    if (!ix) return 1;

    int32_t method = explo_method(ix);
    uint32_t count = explo_count(ix);
    wprintf(L"method      : %d (%ls)\n", method, method == EXPLO_METHOD_MFT ? L"MFT" : method == EXPLO_METHOD_WALK ? L"walk" : L"none");
    { wchar_t nb[512]; explo_note(ix, nb, 512); wprintf(L"note        : %ls\n", nb[0] ? nb : L"(none)"); }
    wprintf(L"nodes       : %u\n", count);

    // Structural check: CSR consistency and dir totals = sum of children.
    uint64_t files = 0, dirs = 0, fileBytes = 0, bad = 0;
    ExploNodeInfo ni{}, ci{};
    for (uint32_t i = 0; i < count; i++) {
        explo_node(ix, i, &ni);
        if (ni.flags & EXPLO_NODE_DIR) {
            if (i) dirs++;
            uint64_t s = 0, a = 0;
            for (uint32_t c = ni.first_child; c < ni.first_child + ni.child_count; c++) {
                if (!explo_node(ix, c, &ci) || ci.parent != i) { bad++; break; }
                s += ci.size; a += ci.allocated;
            }
            if (s != ni.size || a != ni.allocated) bad++;
        } else { files++; fileBytes += ni.size; if (ni.child_count) bad++; }
    }
    explo_node(ix, 0, &ni);
    wprintf(L"root path   : %ls (parent=%u)\n", PathOf(ix, 0).c_str(), ni.parent);
    wprintf(L"root size   : %llu bytes (allocated %llu)\n", (unsigned long long)ni.size, (unsigned long long)ni.allocated);
    wprintf(L"files/dirs  : %llu files, %llu dirs (excl. root), sum of file sizes %llu\n",
            (unsigned long long)files, (unsigned long long)dirs, (unsigned long long)fileBytes);
    wprintf(L"consistency : %ls (%llu problems)\n", bad ? L"FAIL" : L"ok", (unsigned long long)bad);
    if (explo_node(ix, count, &ci) != 0) wprintf(L"bad-id check: FAIL\n");

    std::vector<std::pair<uint64_t, uint32_t>> kids;
    for (uint32_t c = ni.first_child; c < ni.first_child + ni.child_count; c++) { explo_node(ix, c, &ci); kids.push_back({ci.size, c}); }
    std::sort(kids.begin(), kids.end(), [](auto& a, auto& b) { return a.first > b.first; });
    wprintf(L"largest children of root:\n");
    for (size_t k = 0; k < kids.size() && k < 5; k++) {
        explo_node(ix, kids[k].second, &ci);
        wprintf(L"  %12llu  %ls%ls\n", (unsigned long long)ci.size, Name(ix, kids[k].second).c_str(), (ci.flags & EXPLO_NODE_DIR) ? L"\\" : L"");
    }

    uint32_t ids[10];
    int32_t total = explo_search(ix, query, ids, 10);
    wprintf(L"search \"%ls\": %d matches, top %d:\n", query, total, std::min(total, 10));
    for (int32_t k = 0; k < total && k < 10; k++) {
        explo_node(ix, ids[k], &ci);
        wprintf(L"  %12llu  %ls\n", (unsigned long long)ci.size, PathOf(ix, ids[k]).c_str());
    }
    int32_t total2 = explo_search(ix, L"model", nullptr, 0);
    wprintf(L"search \"model\" (count only): %d matches\n", total2);
    explo_free(ix);
    return bad ? 1 : 0;
}
