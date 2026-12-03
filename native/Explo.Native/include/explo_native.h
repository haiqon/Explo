// Explo, MIT License. See LICENSE.
// Public C ABI of Explo.Native (storage engine: scanner, flat node model, name search).
// The engine behind it is derived from WarpTree (https://github.com/So2K/WarpTree),
//   Copyright (c) 2026 So2K, MIT License.
#pragma once
#include <stdint.h>
#include <stddef.h>   /* wchar_t for C compilers */
#ifdef __cplusplus
extern "C" {
#endif
#ifdef EXPLO_NATIVE_BUILD
#define EXPLO_API __declspec(dllexport)
#else
#define EXPLO_API __declspec(dllimport)
#endif
typedef struct ExploIndex ExploIndex;

enum { EXPLO_SCAN_AUTO = 0, EXPLO_SCAN_WALK_ONLY = 1, EXPLO_SCAN_MFT_ONLY = 2 };   // MFT_ONLY: API 1.1, fails instead of walking          // flags for explo_scan
enum { EXPLO_METHOD_NONE = 0, EXPLO_METHOD_MFT = 1, EXPLO_METHOD_WALK = 2 };
enum { EXPLO_NODE_DIR = 1 };

typedef struct ExploNodeInfo {
    uint32_t parent;        // UINT32_MAX for the root
    uint32_t first_child;   // index of first child in CSR order; children are contiguous
    uint32_t child_count;
    uint32_t flags;         // EXPLO_NODE_DIR ...
    uint64_t size;          // logical bytes (dirs: subtree total)
    uint64_t allocated;     // on-disk bytes (dirs: subtree total), 0 if unknown
    int64_t  mtime;         // FILETIME ticks (100 ns since 1601), 0 if unknown
} ExploNodeInfo;

EXPLO_API int32_t     explo_api_version(void);   // return 2 since API 1.2 (explo_scan2, explo_export)
// Scans a directory or drive root (e.g. L"C:\\" or L"D:\\Projects"). AUTO uses the MFT reader when the
// process is elevated and the path is an NTFS volume root, else the parallel walk. progress may be NULL;
// it is called from worker threads with the number of items found so far; returning non-zero cancels.
typedef int32_t (*explo_progress_fn)(uint64_t items, void* user);
EXPLO_API ExploIndex* explo_scan(const wchar_t* root, int32_t flags, explo_progress_fn progress, void* user, int32_t* error); // error: 0 ok, else Win32 error / negative engine code
// API 1.2: the same with a number of threads for the walk (0: the default) and, while a walk runs, what it has found
// so far, every second or two: the folders large enough to see and the 1000 largest files, parents before children
// (parent: position in the same call, UINT32_MAX for the root). Called from one thread of the scan, never after it.
typedef struct ExploPartialNode { uint32_t parent, dir; uint64_t size; uint32_t name_offset, name_length; } ExploPartialNode;
typedef void (*explo_partial_fn)(const ExploPartialNode* nodes, int32_t count, const wchar_t* names, uint64_t items, void* user);
EXPLO_API ExploIndex* explo_scan2(const wchar_t* root, int32_t flags, int32_t threads, explo_progress_fn progress, explo_partial_fn partial, void* user, int32_t* error);
EXPLO_API uint32_t    explo_denied(const ExploIndex* ix);   // API 1.2: folders the walk could not read (0 for the MFT)
// API 1.2: seconds: scan, then summed over the walk's threads: opening folders, reading lists, keeping records, waiting
// for work; then building the tree and totals; last the number of threads. Returns how many were written.
enum { EXPLO_TIMINGS = 7 };
EXPLO_API int32_t     explo_timings(const ExploIndex* ix, double* out, int32_t cap);
// API 1.2: every node at once into arrays of explo_count elements; returns the pool that name offsets point into.
EXPLO_API const wchar_t* explo_export(const ExploIndex* ix, uint32_t* parent, uint32_t* first, uint32_t* kids, uint32_t* flags, uint64_t* size, uint32_t* name_offset, uint16_t* name_length);
EXPLO_API void        explo_free(ExploIndex* ix);
EXPLO_API int32_t     explo_method(const ExploIndex* ix);
// Added in API 1.1: why the MFT reader was not used (e.g. "no admin: walking"), empty when it was. Returns the length.
EXPLO_API int32_t     explo_note(const ExploIndex* ix, wchar_t* buf, int32_t cap);
// API 1.1: the note of the last explo_scan on the calling thread, also when it failed.
EXPLO_API int32_t     explo_last_note(wchar_t* buf, int32_t cap);
EXPLO_API uint32_t    explo_count(const ExploIndex* ix);   // node 0 is the root
EXPLO_API int32_t     explo_node(const ExploIndex* ix, uint32_t id, ExploNodeInfo* out); // 1 ok, 0 bad id
EXPLO_API int32_t     explo_name(const ExploIndex* ix, uint32_t id, wchar_t* buf, int32_t cap); // returns full length (excl. NUL); writes up to cap-1 + NUL
EXPLO_API int32_t     explo_path(const ExploIndex* ix, uint32_t id, wchar_t* buf, int32_t cap);
// Name search using WarpTree's signature prefilter. Same query syntax as upstream (words, *.ext).
// Writes up to cap ids sorted by size descending; returns total number of matches.
EXPLO_API int32_t     explo_search(const ExploIndex* ix, const wchar_t* query, uint32_t* out, int32_t cap);
#ifdef __cplusplus
}
#endif
