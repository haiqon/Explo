// Explo, MIT License. See LICENSE.
// Flat C ABI over the storage engine. New Explo code, except SortedFiles(), which is
// derived from WarpTree (https://github.com/So2K/WarpTree), src/app.cpp (SortedFiles)
//   Copyright (c) 2026 So2K, MIT License.
#ifndef EXPLO_NATIVE_BUILD
#define EXPLO_NATIVE_BUILD
#endif
#include "../include/explo_native.h"
#include "engine.h"
#include "live.h"
#include <execution>
#include <new>

using namespace explo;

// Engine-level error codes (negative; positive values are Win32 errors).
enum : int32_t {
    EXPLO_E_SCAN_FAILED = -1,   // scanner returned nothing
    EXPLO_E_NO_ROOT = -2,       // model has no root (should not happen)
    EXPLO_E_INTERNAL = -3,      // unexpected C++ exception
};

struct ExploIndex {
    // Flat model renumbered in BFS order from the scanned root: node 0 is the root and the
    // children of every node are the contiguous ids [first, first + count). Model::kids is unused.
    std::unique_ptr<Model> m;
    int32_t method = EXPLO_METHOD_NONE;
    uint32_t denied = 0;           // folders the walk could not read
    double timing[EXPLO_TIMINGS] = {};
    std::wstring note;             // why the MFT path was not used, empty if it was
    // Search state, built on the first search (upstream: App::allFiles / App::allMask).
    std::mutex searchMu;
    bool searchReady = false;
    std::vector<uint32_t> files;   // all files, biggest first
    std::vector<uint64_t> masks;   // name signature per entry of files
};

namespace {

// All files, biggest first. Sorting (key, index) pairs keeps the comparisons in cache;
// 12 million files sort in a fraction of the time of an index-chasing comparator.
// Explo: ordered by logical size (then allocated size) as the C API promises; upstream
// ordered by allocated size first. Index 0 is the scanned root here, not a virtual root.
std::vector<uint32_t> SortedFiles(const Model& m) {
    struct K { uint64_t size, alloc; uint32_t i; };
    size_t N = m.n.size();
    unsigned T = std::max(1u, std::min(32u, std::thread::hardware_concurrency()));
    std::vector<std::vector<K>> parts(T);
    size_t per = (N + T - 1) / T;
    ParallelFor(T, [&](size_t t) {
        size_t a = t * per, e = std::min(N, (t + 1) * per);
        auto& v = parts[t];
        v.reserve((e > a ? e - a : 0) * 7 / 8);
        for (size_t i = a; i < e; i++) {
            const Node& x = m.n[i];
            if ((x.flags & (NF_LIVE | NF_DELETED | NF_DIR)) == NF_LIVE && x.ext != NONE) v.push_back({x.size, x.alloc, (uint32_t)i});
        }
    }, T);
    std::vector<K> all;
    size_t tot = 0; for (auto& p : parts) tot += p.size();
    all.reserve(tot);
    for (auto& p : parts) { all.insert(all.end(), p.begin(), p.end()); std::vector<K>().swap(p); }
    std::sort(std::execution::par_unseq, all.begin(), all.end(), [](const K& a, const K& b) {
        if (a.size != b.size) return a.size > b.size;
        if (a.alloc != b.alloc) return a.alloc > b.alloc;
        return a.i < b.i;
    });
    std::vector<uint32_t> out(all.size());
    for (size_t i = 0; i < all.size(); i++) out[i] = all[i].i;
    return out;
}

// BuildModel() puts a virtual "This PC" node at 0 and links children through Model::kids.
// Re-lay the single scanned volume out in BFS order so the root is 0 and siblings are contiguous
// (the kids order, i.e. WarpTree's size sort, is kept).
std::unique_ptr<Model> Renumber(Model& src) {
    if (src.vols.empty() || src.vols[0].node == NONE) return nullptr;
    uint32_t root = src.vols[0].node;
    auto out = std::make_unique<Model>();
    std::vector<Node>& dst = out->n;
    dst.reserve(src.n.size());
    std::vector<uint32_t> newId(src.n.size(), NONE);
    std::vector<uint32_t> order;
    order.reserve(src.n.size());
    order.push_back(root);
    newId[root] = 0;
    for (size_t q = 0; q < order.size(); q++) {
        const Node& x = src.n[order[q]];
        Node y = x;
        y.parent = q == 0 ? NONE : newId[x.parent];
        y.first = (uint32_t)order.size();
        const uint32_t* k = src.kids.data() + x.first;
        for (uint32_t j = 0; j < x.count; j++) { newId[k[j]] = (uint32_t)order.size(); order.push_back(k[j]); }
        dst.push_back(y);
    }
    dst.shrink_to_fit();
    out->names = std::move(src.names);
    out->exts = std::move(src.exts);
    out->vols = std::move(src.vols);
    out->vols[0].node = 0; out->vols[0].offset = 0;
    out->liveNodes = dst.size();
    out->buildSeconds = src.buildSeconds;
    return out;
}

int32_t CopyOut(const std::wstring_view& s, wchar_t* buf, int32_t cap) {
    if (buf && cap > 0) {
        size_t n = std::min<size_t>(s.size(), (size_t)cap - 1);
        if (n) memcpy(buf, s.data(), n * sizeof(wchar_t));
        buf[n] = 0;
    }
    return (int32_t)std::min<size_t>(s.size(), INT32_MAX);
}

thread_local std::wstring g_lastNote;  // note of the last explo_scan on this thread

bool ValidId(const ExploIndex* ix, uint32_t id) { return ix && ix->m && id < ix->m->n.size(); }

}  // namespace

extern "C" {

EXPLO_API int32_t explo_api_version(void) { return 2; }

EXPLO_API ExploIndex* explo_scan(const wchar_t* root, int32_t flags, explo_progress_fn progress, void* user, int32_t* error) {
    return explo_scan2(root, flags, 0, progress, nullptr, user, error);
}

EXPLO_API ExploIndex* explo_scan2(const wchar_t* root, int32_t flags, int32_t threads, explo_progress_fn progress, explo_partial_fn partial, void* user, int32_t* error) {
    int32_t dummy = 0;
    if (!error) error = &dummy;
    *error = 0;
    if (!root || !root[0] || (flags != EXPLO_SCAN_AUTO && flags != EXPLO_SCAN_WALK_ONLY && flags != EXPLO_SCAN_MFT_ONLY)) { *error = ERROR_INVALID_PARAMETER; return nullptr; }
    try {
        std::wstring target = root;
        // "X:" means the drive root, as in WarpTree's ScanTarget; anything else is made absolute.
        bool bareDrive = target.size() == 2 && target[1] == L':';
        if (!bareDrive && target.rfind(L"\\\\?\\", 0) != 0) {
            DWORD need = GetFullPathNameW(target.c_str(), 0, nullptr, nullptr);
            if (need == 0) { *error = (int32_t)GetLastError(); return nullptr; }
            std::wstring full(need, L'\0');
            DWORD got = GetFullPathNameW(target.c_str(), need, full.data(), nullptr);
            if (got == 0 || got >= need) { *error = got == 0 ? (int32_t)GetLastError() : EXPLO_E_INTERNAL; return nullptr; }
            full.resize(got);
            target = std::move(full);
        }
        std::wstring probe = bareDrive ? target + L"\\" : target;
        DWORD attr = GetFileAttributesW(probe.c_str());
        if (attr == INVALID_FILE_ATTRIBUTES) { *error = (int32_t)GetLastError(); return nullptr; }
        if (!(attr & FILE_ATTRIBUTE_DIRECTORY)) { *error = ERROR_DIRECTORY; return nullptr; }

        ScanProgress prog;
        prog.cb = progress;
        prog.user = user;
        struct Told { explo_partial_fn fn; void* user; } told{partial, user};
        if (partial) {
            prog.partialUser = &told;
            prog.partial = [](const PartialScan& p, void* u) {
                auto* t = (Told*)u;
                static_assert(sizeof(PartialNode) == sizeof(ExploPartialNode), "same layout");
                t->fn((const ExploPartialNode*)p.nodes.data(), (int32_t)p.nodes.size(), p.names.data(), p.items, t->user);
            };
        }
        std::wstring note;
        auto scan = ScanTarget(target, flags == EXPLO_SCAN_WALK_ONLY, &prog, &note, (unsigned)std::clamp(threads, 0, 32), flags == EXPLO_SCAN_MFT_ONLY);
        g_lastNote = note;
        if (prog.Cancelled()) { *error = ERROR_CANCELLED; return nullptr; }
        if (!scan) { *error = prog.lost ? (int32_t)prog.lost : EXPLO_E_SCAN_FAILED; return nullptr; }
        uint32_t denied = scan->denied;
        double timing[EXPLO_TIMINGS] = {scan->seconds, scan->openSec, scan->listSec, scan->recordSec, scan->waitSec, 0, (double)scan->threads};
        double t0 = NowSec();
        int32_t method = scan->mft ? EXPLO_METHOD_MFT : EXPLO_METHOD_WALK;

        std::vector<std::shared_ptr<VolScan>> scans{std::move(scan)};
        auto model = BuildModel(std::move(scans));
        auto flat = model ? Renumber(*model) : nullptr;
        model.reset();
        if (!flat || flat->n.empty()) { *error = EXPLO_E_NO_ROOT; return nullptr; }

        auto* ix = new ExploIndex();
        ix->m = std::move(flat);
        ix->method = method;
        ix->denied = denied;
        timing[5] = NowSec() - t0;
        std::copy(timing, timing + EXPLO_TIMINGS, ix->timing);
        ix->note = std::move(note);
        return ix;
    } catch (const std::bad_alloc&) {
        *error = ERROR_NOT_ENOUGH_MEMORY;
    } catch (...) {
        *error = EXPLO_E_INTERNAL;
    }
    return nullptr;
}

EXPLO_API void explo_free(ExploIndex* ix) { delete ix; }

EXPLO_API int32_t explo_method(const ExploIndex* ix) { return ix ? ix->method : EXPLO_METHOD_NONE; }

EXPLO_API int32_t explo_last_note(wchar_t* buf, int32_t cap) { return CopyOut(g_lastNote, buf, cap); }

EXPLO_API int32_t explo_note(const ExploIndex* ix, wchar_t* buf, int32_t cap) { return ix ? CopyOut(ix->note, buf, cap) : CopyOut(L"", buf, cap); }

EXPLO_API uint32_t explo_count(const ExploIndex* ix) { return ix && ix->m ? (uint32_t)ix->m->n.size() : 0; }

EXPLO_API uint32_t explo_denied(const ExploIndex* ix) { return ix ? ix->denied : 0; }

EXPLO_API int32_t explo_timings(const ExploIndex* ix, double* out, int32_t cap) {
    if (!ix || !out) return 0;
    int32_t n = std::min<int32_t>(cap, EXPLO_TIMINGS);
    for (int32_t i = 0; i < n; i++) out[i] = ix->timing[i];
    return n;
}

EXPLO_API const wchar_t* explo_export(const ExploIndex* ix, uint32_t* parent, uint32_t* first, uint32_t* kids, uint32_t* flags, uint64_t* size, uint32_t* nameOff, uint16_t* nameLen) {
    if (!ix || !ix->m) return nullptr;
    const Model& m = *ix->m;
    const size_t B = 65536, n = m.n.size();
    ParallelFor((n + B - 1) / B, [&](size_t b) {
        for (size_t i = b * B, e = std::min(n, i + B); i < e; i++) {
            const Node& x = m.n[i];
            parent[i] = x.parent; first[i] = x.first; kids[i] = x.count;
            flags[i] = (x.flags & NF_DIR) ? EXPLO_NODE_DIR : 0;
            size[i] = x.size; nameOff[i] = x.nameOff; nameLen[i] = x.nameLen;
        }
    });
    return m.names.data();
}

EXPLO_API int32_t explo_node(const ExploIndex* ix, uint32_t id, ExploNodeInfo* out) {
    if (!ValidId(ix, id) || !out) return 0;
    const Node& x = ix->m->n[id];
    out->parent = x.parent;
    out->first_child = x.first;
    out->child_count = x.count;
    out->flags = (x.flags & NF_DIR) ? EXPLO_NODE_DIR : 0;
    out->size = x.size;
    out->allocated = x.alloc;
    out->mtime = UnixToFileTime(x.mtime);
    return 1;
}

EXPLO_API int32_t explo_name(const ExploIndex* ix, uint32_t id, wchar_t* buf, int32_t cap) {
    if (!ValidId(ix, id)) return CopyOut({}, buf, cap);
    return CopyOut(ix->m->Name(id), buf, cap);
}

EXPLO_API int32_t explo_path(const ExploIndex* ix, uint32_t id, wchar_t* buf, int32_t cap) {
    if (!ValidId(ix, id)) return CopyOut({}, buf, cap);
    try {
        // Same joining rule as WarpTree's Model::Path, but the scanned root (id 0, whose name is the
        // full root path) is part of the chain.
        const Model& m = *ix->m;
        std::vector<uint32_t> chain;
        for (uint32_t i = id; i != NONE; i = m.n[i].parent) { chain.push_back(i); if (i == 0) break; }
        std::wstring p;
        for (size_t k = chain.size(); k-- > 0;) {
            auto nm = m.Name(chain[k]);
            if (!p.empty() && p.back() != L'\\') p += L'\\';
            p.append(nm.data(), nm.size());
        }
        return CopyOut(p, buf, cap);
    } catch (...) {
        return CopyOut({}, buf, cap);
    }
}

EXPLO_API int32_t explo_search(const ExploIndex* cix, const wchar_t* query, uint32_t* out, int32_t cap) {
    if (!cix || !cix->m) return 0;
    auto* ix = const_cast<ExploIndex*>(cix);  // lazily built search tables only
    try {
        {
            std::lock_guard<std::mutex> lk(ix->searchMu);
            if (!ix->searchReady) {
                ix->files = SortedFiles(*ix->m);
                BuildMasks(*ix->m, ix->files, ix->masks);
                ix->searchReady = true;
            }
        }
        SearchQuery q = ParseQuery(*ix->m, query ? std::wstring(query) : std::wstring());
        std::atomic<uint64_t> gen{0};
        std::vector<uint32_t> res;
        RunSearch(*ix->m, ix->files.data(), ix->files.size(), q, gen, 0, res, ix->masks.data());
        if (out && cap > 0) {
            size_t n = std::min<size_t>(res.size(), (size_t)cap);
            if (n) memcpy(out, res.data(), n * sizeof(uint32_t));
        }
        return (int32_t)std::min<size_t>(res.size(), INT32_MAX);
    } catch (...) {
        return 0;
    }
}

}  // extern "C"
