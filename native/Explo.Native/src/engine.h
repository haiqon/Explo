// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/app.cpp (forward declarations)
//   and src/search.cpp (SearchQuery)
//   Copyright (c) 2026 So2K, MIT License.
// Internal declarations shared by the engine and the C API (upstream kept them at the top of app.cpp).
#pragma once
#include "model.h"
#include <memory>

namespace explo {

std::shared_ptr<VolScan> ScanTarget(const std::wstring& target, bool forceWalk, ScanProgress* prog, std::wstring* note, unsigned threads = 0, bool mftOnly = false);

struct SearchQuery {
    std::vector<std::wstring> terms;  // folded
    uint32_t extId = NONE;
    bool hasExt = false;
    bool impossible = false;          // e.g. an extension nobody has
};

uint64_t NameMask(const wchar_t* s, int n);
SearchQuery ParseQuery(const Model& m, const std::wstring& q);
bool QueryRefines(const std::wstring& nq, const std::wstring& oq, const Model& m);
bool RunSearch(const Model& m, const uint32_t* src, size_t n, const SearchQuery& q, const std::atomic<uint64_t>& gen, uint64_t myGen, std::vector<uint32_t>& out, const uint64_t* masks);
void BuildMasks(const Model& m, const std::vector<uint32_t>& files, std::vector<uint64_t>& out);

}  // namespace explo
