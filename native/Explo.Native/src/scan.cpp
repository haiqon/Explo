// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/scan.cpp
//   Copyright (c) 2026 So2K, MIT License.
// Picks the fastest scanner for a target and fills volume info.
#include "common.h"
#include <memory>

namespace explo {

std::shared_ptr<VolScan> ScanTarget(const std::wstring& targetIn, bool forceWalk, ScanProgress* prog, std::wstring* note, unsigned threads, bool mftOnly) {
    auto s = std::make_shared<VolScan>();
    std::wstring t = targetIn;
    if (t.size() == 2 && t[1] == L':') t += L'\\';
    bool isDrive = t.size() == 3 && t[1] == L':' && t[2] == L'\\';
    if (isDrive) t[0] = (wchar_t)towupper(t[0]);
    s->root = t;
    wchar_t volName[MAX_PATH + 1] = {}, fsName[MAX_PATH + 1] = {};
    std::wstring volRoot = isDrive ? t : t.substr(0, 3);
    if (GetVolumeInformationW(volRoot.c_str(), volName, MAX_PATH, nullptr, nullptr, nullptr, fsName, MAX_PATH)) {
        s->label = volName; s->fs = fsName;
    }
    ULARGE_INTEGER fa{}, tot{}, fr{};
    if (GetDiskFreeSpaceExW(volRoot.c_str(), &fa, &tot, &fr)) { s->total = tot.QuadPart; s->freeBytes = fr.QuadPart; }
    double t0 = NowSec();
    if (isDrive && !forceWalk && s->fs == L"NTFS") {
        if (IsElevated()) {
            std::wstring err;
            if (ScanVolumeMft(t[0], *s, prog, err)) { s->root = t; if (note && s->viaRecords) *note = L"raw reads refused: MFT records through the file system"; return s; }
            if (prog && prog->Cancelled()) return nullptr;  // Explo: cancelled, do not fall back to a walk
            if (note) *note = L"MFT failed (" + err + L"), walking";
        } else if (note) *note = L"no admin: walking";
    } else if (note) *note = !isDrive ? L"not a drive root: walking" : forceWalk ? L"walk requested" : L"file system is " + s->fs + L": walking";
    if (mftOnly) { if (note) { auto p = note->rfind(L", walking"); if (p != std::wstring::npos) note->resize(p); auto q = note->rfind(L": walking"); if (q != std::wstring::npos) note->resize(q); } return nullptr; }  // Explo: MFT or nothing
    s->nodes.clear(); s->names.clear();
    if (prog) prog->Reset();
    if (!ScanWalk(t, *s, prog, threads)) { if (prog) prog->lost = s->lost; return nullptr; }
    s->seconds = NowSec() - t0;
    return s;
}

}  // namespace explo
