// Explo, MIT License. See LICENSE.
// What a walk has found so far, readable while it runs: folder totals kept up to date as folders are read, and the
// largest files. Snapshots hold only what is large enough to see, so one costs milliseconds on a drive of millions.
// New Explo code.
#pragma once
#include "common.h"
#include <memory>

namespace explo {

struct PartialNode { uint32_t parent; uint32_t dir; uint64_t size; uint32_t nameOff, nameLen; };   // parent: index in the same snapshot, NONE for the root; parents come first
struct PartialScan { std::vector<PartialNode> nodes; std::vector<wchar_t> names; uint64_t items = 0; };

class LiveTree {
public:
    static const size_t TOP = 1000;        // largest files kept (the "Heaviest files" list shows as many)
    static const uint64_t SHARE = 3000;    // folders of at least 1/3000 of the total are in a snapshot

    explicit LiveTree(unsigned threads) : local(threads), chunks(MAXCHUNK) {}
    ~LiveTree() { for (auto& c : chunks) delete[] c.load(); }

    uint32_t AddDir(unsigned tid, uint32_t parent, const wchar_t* name, uint32_t len) {
        uint32_t id = count.fetch_add(1);
        if ((id >> BITS) >= MAXCHUNK) return NONE;   // beyond 268 million folders there is no live view of the rest
        Dir& d = At(id);
        d.parent = parent; d.name = Keep(tid, name, len); d.len = len;
        d.ready.store(1, std::memory_order_release);
        return id;
    }

    // Once per folder read: what its files add up to.
    void AddBytes(uint32_t dir, uint64_t bytes) {
        if (!bytes) return;
        for (uint32_t d = dir; d != NONE; d = At(d).parent) At(d).size.fetch_add(bytes, std::memory_order_relaxed);
    }

    bool Large(unsigned tid, uint64_t size) const { return size > local[tid].least; }

    void AddFile(unsigned tid, uint32_t dir, uint64_t size, const wchar_t* name, uint32_t len) {
        Local& l = local[tid];
        std::lock_guard<std::mutex> lk(l.mu);
        if (l.top.size() >= TOP) { std::pop_heap(l.top.begin(), l.top.end(), More); l.top.pop_back(); }
        l.top.push_back({size, dir, Keep(tid, name, len), len});
        std::push_heap(l.top.begin(), l.top.end(), More);
        if (l.top.size() >= TOP) l.least = l.top.front().size;
    }

    void Snapshot(PartialScan& out) {
        out.nodes.clear(); out.names.clear();
        uint32_t n = std::min<uint32_t>(count.load(), (uint32_t)(MAXCHUNK << BITS));
        if (n == 0) return;
        std::vector<File> files;
        for (auto& l : local) { std::lock_guard<std::mutex> lk(l.mu); files.insert(files.end(), l.top.begin(), l.top.end()); }
        std::sort(files.begin(), files.end(), More);
        if (files.size() > TOP) files.resize(TOP);
        uint64_t least = std::max<uint64_t>(1, At(0).size.load() / SHARE);
        std::vector<uint32_t> at(n, NONE);
        std::vector<uint32_t> chain;
        auto put = [&](uint32_t d) {
            for (; d != NONE && d < n && at[d] == NONE; d = At(d).parent) chain.push_back(d);
            while (!chain.empty()) {
                uint32_t c = chain.back(); chain.pop_back();
                Dir& x = At(c);
                at[c] = (uint32_t)out.nodes.size();
                Emit(out, x.parent == NONE ? NONE : at[x.parent], 1, x.size.load(std::memory_order_relaxed), x.name, x.len);
            }
        };
        put(0);
        for (uint32_t d = 1; d < n; d++) {
            if (!Exists(d)) continue;
            if (At(d).size.load(std::memory_order_relaxed) >= least) put(d);
        }
        for (auto& f : files) { if (f.dir >= n) continue; put(f.dir); Emit(out, at[f.dir], 0, f.size, f.name, f.len); }
    }

private:
    struct Dir { uint32_t parent = NONE, len = 0; const wchar_t* name = nullptr; std::atomic<uint64_t> size{0}; std::atomic<uint32_t> ready{0}; };
    struct File { uint64_t size; uint32_t dir; const wchar_t* name; uint32_t len; };
    struct Local {
        std::mutex mu;
        std::vector<File> top;             // min-heap by size
        uint64_t least = 0;                // read and written by its own thread
        std::vector<std::unique_ptr<wchar_t[]>> blocks;
        size_t used = 0, cap = 0;
    };
    static const unsigned BITS = 16;
    static const size_t MAXCHUNK = 4096;
    static bool More(const File& a, const File& b) { return a.size > b.size; }

    std::vector<Local> local;
    std::vector<std::atomic<Dir*>> chunks;
    std::atomic<uint32_t> count{0};

    bool Exists(uint32_t id) {
        Dir* c = chunks[id >> BITS].load(std::memory_order_acquire);
        return c && c[id & ((1u << BITS) - 1)].ready.load(std::memory_order_acquire);
    }

    Dir& At(uint32_t id) {
        auto& slot = chunks[id >> BITS];
        Dir* c = slot.load(std::memory_order_acquire);
        if (!c) {
            Dir* made = new Dir[1u << BITS];
            if (slot.compare_exchange_strong(c, made)) c = made; else delete[] made;
        }
        return c[id & ((1u << BITS) - 1)];
    }

    // Names stay where they are until the walk ends, so a snapshot can read them without a lock.
    const wchar_t* Keep(unsigned tid, const wchar_t* s, uint32_t len) {
        Local& l = local[tid];
        if (l.cap - l.used < len) { l.cap = std::max<size_t>(32768, len); l.used = 0; l.blocks.emplace_back(new wchar_t[l.cap]); }
        wchar_t* p = l.blocks.back().get() + l.used;
        memcpy(p, s, len * sizeof(wchar_t));
        l.used += len;
        return p;
    }

    static void Emit(PartialScan& out, uint32_t parent, uint32_t dir, uint64_t size, const wchar_t* name, uint32_t len) {
        out.nodes.push_back({parent, dir, size, (uint32_t)out.names.size(), len});
        out.names.insert(out.names.end(), name, name + len);
    }
};

}  // namespace explo
