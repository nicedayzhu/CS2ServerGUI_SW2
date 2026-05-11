/**
 * CS2ServerGUI Native Companion DLL
 * Provides CServerSideClient vtable hooks, protobuf message parsing,
 * ConVar/Command full iteration, StringTable enumeration, and entity schema walking.
 * All adapted from the original CS2ServerGUI with ImGui output replaced by JSON/string building.
 * Minimizes s2sdk linking dependencies: uses raw pointer casts and inline structures only.
 */
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#define EXPORT __declspec(dllexport)

#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cstdarg>

// s2sdk headers (header-only structs and inline methods only)
#include <networksystem/inetworkmessages.h>
#include <tier1/utlstring.h>
#include <tier1/bitbuf.h>
#include <icvar.h>
#include <networkstringtabledefs.h>
#include <entity2/entityinstance.h>
#include <schemasystem/schemasystem.h>

// Protobuf for clc_Move
#include "netmessages.pb.h"
#include "usercmd.pb.h"
#include "cs_usercmd.pb.h"

// Memory reading helper: reads bytes at an address
static inline int PeekI32(const void* p) { int v = 0; memcpy(&v, p, 4); return v; }
static inline unsigned PeekU32(const void* p) { unsigned v = 0; memcpy(&v, p, 4); return v; }
static inline float PeekF32(const void* p) { float v = 0; memcpy(&v, p, 4); return v; }
static inline long long PeekI64(const void* p) { long long v = 0; memcpy(&v, p, 8); return v; }
static inline void* PeekPtr(const void* p) { void* v = 0; memcpy(&v, p, sizeof(v)); return v; }
static inline const char* PeekStr(const void* p) { return (const char*)PeekPtr(p); }

// Simple string buffer for JSON building (avoids all CUtlString/CBufferString linking)
struct StrBuf { char* buf; int cap; int len; bool overflow; };
static void BufAdd(StrBuf& b, const char* s, int n) {
	if (b.overflow) return;
	if (b.len + n >= b.cap) { b.overflow = true; return; }
	memcpy(b.buf + b.len, s, n); b.len += n; b.buf[b.len] = 0;
}
static void BufFmt(StrBuf& b, const char* fmt, ...) {
	if (b.overflow) return;
	va_list args; va_start(args, fmt);
	int n = vsnprintf(b.buf + b.len, b.cap - b.len, fmt, args);
	va_end(args);
	if (n <= 0) return;
	if (n >= b.cap - b.len) { b.overflow = true; return; }
	b.len += n; b.buf[b.len] = 0;
}
static void BufJsonStr(StrBuf& b, const char* s) {
	if (!s) { BufAdd(b, "null", 4); return; }
	for (; *s; ) {
		unsigned char c = (unsigned char)*s;
		// JSON special chars
		if      (c == '"')  { BufAdd(b, "\\\"", 2); s++; continue; }
		else if (c == '\\') { BufAdd(b, "\\\\", 2); s++; continue; }
		else if (c == '\n') { BufAdd(b, "\\n",  2); s++; continue; }
		else if (c == '\r') { BufAdd(b, "\\r",  2); s++; continue; }
		else if (c == '\t') { BufAdd(b, "\\t",  2); s++; continue; }
		// Non-ASCII: try UTF-8 decoding first, fall back to per-byte \u escape
		else if (c >= 0x80) {
			int ulen = 0; unsigned codepoint = 0;
			if      ((c & 0xE0) == 0xC0) { ulen = 2; codepoint = c & 0x1F; }
			else if ((c & 0xF0) == 0xE0) { ulen = 3; codepoint = c & 0x0F; }
			else if ((c & 0xF8) == 0xF0) { ulen = 4; codepoint = c & 0x07; }
			bool valid = (ulen >= 2);
			for (int j = 1; valid && j < ulen; j++) {
				unsigned char nc = (unsigned char)s[j];
				if (!nc || (nc & 0xC0) != 0x80) valid = false;
				else codepoint = (codepoint << 6) | (nc & 0x3F);
			}
			if (valid && ulen >= 2) {
				if (codepoint <= 0xFFFF) {
					char esc[7]; snprintf(esc, sizeof(esc), "\\u%04x", codepoint);
					BufAdd(b, esc, 6);
				} else {
					unsigned high = 0xD800 + ((codepoint - 0x10000) >> 10);
					unsigned low  = 0xDC00 + ((codepoint - 0x10000) & 0x3FF);
					char esc1[7], esc2[7];
					snprintf(esc1, sizeof(esc1), "\\u%04x", high);
					snprintf(esc2, sizeof(esc2), "\\u%04x", low);
					BufAdd(b, esc1, 6); BufAdd(b, esc2, 6);
				}
				s += ulen;
			} else {
				char esc[7]; snprintf(esc, sizeof(esc), "\\u%04x", c);
				BufAdd(b, esc, 6);
				s++;
			}
			continue;
		}
		// ASCII control chars (including DEL)
		else if (c < 0x20 || c == 0x7F) {
			char esc[7]; snprintf(esc, sizeof(esc), "\\u%04x", c);
			BufAdd(b, esc, 6); s++; continue;
		}
		else { BufAdd(b, s, 1); s++; }
	}
}

extern "C" {

typedef void (*NetMsgCallback)(int direction, int msgId, const char* name, const char* data, int playerId, const char* senderName);

struct VTableHook { void* entry; void* original; DWORD oldProt; };
static VTableHook g_filterHook, g_sendHook;
static NetMsgCallback g_callback;
static bool g_installed;

// ============ Net message hooks ============
static bool Hook_FilterMessage(void* pThis, void* pMsg, void* pNetChan)
{
	auto* pData = (CNetMessage*)pMsg;
	auto* info = pData->GetNetMessage()->GetNetMessageInfo();
	int msgId = info->m_MessageId;
	char nameBuf[128] = {}, dataBuf[4096] = {};

	strncpy(nameBuf, info->m_pBinding->GetName(), 127);

	// clc_Move = 21 (from CLC_Messages enum in netmessages.pb.h)
	if (msgId == 21) {
		auto* msg = pData->ToPB<CCLCMsg_Move>();
		if (msg && msg->has_data()) {
			CSGOUserCmdPB userCmd;
			userCmd.ParseFromArray(msg->data().data(), msg->data().size());
			strncpy(dataBuf, userCmd.DebugString().c_str(), 4095);
		}
	} else {
		snprintf(dataBuf, 4095, "[msgId=%d]", msgId);
	}

	// Retrieve the sender's player name from INetworkMessageProcessingPreFilterCustom::m_Name.
	// pThis IS the INetworkMessageProcessingPreFilterCustom sub-object pointer.
	// Layout (Windows): pad1[0x40]=64 bytes, then INetChannel* m_NetChannel@80, ..., CUtlString m_Name@216
	// CUtlString stores its buffer as a char* at offset 0, so PeekStr(pThis+216) = name string.
	// Source: SwiftlyS2 serversideclient.h INetworkMessageProcessingPreFilterCustom definition.
	char senderBuf[128] = {};
	{
		auto* sub = (uint8_t*)pThis;
		// CUtlString m_Name is at offset 216 (Windows). CUtlString::m_pString is the first member (char*).
		const char* name = *(const char**)(sub + 216);
		if (name && (uintptr_t)name > 0x10000) // basic sanity: valid pointer range
			strncpy(senderBuf, name, 127);
	}

	if (g_callback) g_callback(0, msgId, nameBuf, dataBuf, 0, senderBuf);
	auto orig = (bool(*)(void*,void*,void*))g_filterHook.original;
	return orig ? orig(pThis, pMsg, pNetChan) : true;
}

static bool Hook_SendNetMessage(void* pThis, void* pMsg, int bufType)
{
	auto* pData = (CNetMessage*)pMsg;
	auto* info = pData->GetNetMessage()->GetNetMessageInfo();
	char nameBuf[128] = {}, dataBuf[4096] = {};
	strncpy(nameBuf, info->m_pBinding->GetName(), 127);
	snprintf(dataBuf, 4095, "[msgId=%d]", info->m_MessageId);
	if (g_callback) g_callback(1, info->m_MessageId, nameBuf, dataBuf, 0, "");
	auto orig = (bool(*)(void*,void*,int))g_sendHook.original;
	return orig ? orig(pThis, pMsg, bufType) : true;
}

// ============ VTable patching ============
static void patchEntry(VTableHook* h, void* vt, int idx, void* hook)
{
	h->entry = (void**)((uint8_t*)vt + idx * sizeof(void*));
	h->original = *(void**)h->entry;
	VirtualProtect(h->entry, 8, PAGE_READWRITE, &h->oldProt);
	*(void**)h->entry = hook;
	VirtualProtect(h->entry, 8, h->oldProt, &h->oldProt);
}

EXPORT int InstallNetHooks(void* filterVTable, void* sendNetVTable, NetMsgCallback cb)
{
	if (g_installed) return 0;
	g_callback = cb;
	if (filterVTable) patchEntry(&g_filterHook, filterVTable, 0, (void*)Hook_FilterMessage);
	if (sendNetVTable) patchEntry(&g_sendHook, sendNetVTable, 15, (void*)Hook_SendNetMessage);
	g_installed = true;
	return 1;
}

EXPORT void RemoveNetHooks()
{
	if (!g_installed) return;
	VTableHook* hooks[] = {&g_filterHook, &g_sendHook};
	for (int i = 0; i < 2; i++) {
		if (hooks[i]->original) {
			DWORD old;
			VirtualProtect(hooks[i]->entry, 8, PAGE_READWRITE, &old);
			*(void**)hooks[i]->entry = hooks[i]->original;
			VirtualProtect(hooks[i]->entry, 8, old, &old);
		}
	}
	g_installed = false;
	g_callback = nullptr;
}

// ============ ConVar/Command full iteration (raw ICvar vtable) ============

// Minimal ConVarRef/ConCommandRef structs (avoid s2sdk non-inline methods)
struct RawConVarRef { uint16 idx; };
struct RawConCommandRef { uint16 idx; int pad; };

// ICvar vtable function types
typedef void* (*ICvar_GetConVarData_t)(void* icvar, RawConVarRef ref);
typedef void* (*ICvar_GetConCommandData_t)(void* icvar, RawConCommandRef ref);

// ConVarData layout (from tier1/convar.h, 64-bit, all pointers are 8 bytes):
// +0x00: const char* m_pszName
// +0x08: CVValue_t*  m_defaultValue
// +0x10: CVValue_t*  m_minValue
// +0x18: CVValue_t*  m_maxValue
// +0x20: const char* m_pszHelpString
// +0x28: EConVarType m_eVarType   (int, 4 bytes)
// +0x2A: short       m_Version    (2 bytes)
// +0x2C: unsigned    m_iTimesChanged (4 bytes)
// +0x30: uint64      m_nFlags
//
// ConCommandData layout (from tier1/convar.h):
// +0x00: const char* m_pszName
// +0x08: const char* m_pszHelpString
// +0x10: uint64      m_nFlags

EXPORT int EnumerateAllConVars(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<128) return 0;
	auto** vt = *(void***)icvarPtr;
	auto getData = (ICvar_GetConVarData_t)vt[43]; // GetConVarData idx (IAppSystem=11 + ICvar method #32)

	StrBuf sb = { buffer, bufferSize, 0, false };
	BufAdd(sb, "[", 1);
	bool first = true;
	for (uint16 i = 0; i < 65535; i++)
	{
		RawConVarRef ref = { i };
		void* data = getData(icvarPtr, ref);
		if (!data) break; // sentinel

		const char* name = PeekStr(data);                        // +0x00 m_pszName
		const char* desc = PeekStr((uint8_t*)data + 0x20);       // +0x20 m_pszHelpString
		uint64 flags = *(uint64*)((uint8_t*)data + 0x30);        // +0x30 m_nFlags
		int type = *(int*)((uint8_t*)data + 0x28);               // +0x28 m_eVarType

		// Type name from type enum
		const char* typeName = "?";
		switch (type) { case 0: typeName="bool"; break; case 1: typeName="int16"; break; case 2: typeName="uint16"; break; case 3: typeName="int32"; break; case 4: typeName="uint32"; break; case 5: typeName="int64"; break; case 6: typeName="uint64"; break; case 7: typeName="float32"; break; case 8: typeName="float64"; break; case 9: typeName="string"; break; case 10: typeName="color"; break; case 11: typeName="vector2"; break; case 12: typeName="vector3"; break; case 13: typeName="vector4"; break; case 14: typeName="qangle"; break; default: break; }

		int checkpoint = sb.len;
		if (!first) BufAdd(sb, ",", 1); first = false;
		BufAdd(sb, "{\"name\":\"", 9); BufJsonStr(sb, name ? name : "?");
		BufAdd(sb, "\",\"type\":\"", 10); BufAdd(sb, typeName, (int)strlen(typeName));
		BufFmt(sb, "\",\"default\":\"\",\"flags\":%llu,\"desc\":\"", flags);
		BufJsonStr(sb, desc ? desc : "");
		BufAdd(sb, "\"}", 2);
		// If we ran out of space mid-entry, roll back and stop
		if (sb.overflow) { sb.len = checkpoint; sb.overflow = false; break; }
	}
	BufAdd(sb, "]", 1);
	return sb.len;
}

EXPORT int EnumerateAllCommands(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<128) return 0;
	auto** vt = *(void***)icvarPtr;
	auto getCmdData = (ICvar_GetConCommandData_t)vt[46]; // GetConCommandData idx (IAppSystem=11 + ICvar method #35)

	// Get sentinel
	RawConCommandRef sentinelRef = { 0xFFFF, 0 };
	void* sentinel = getCmdData(icvarPtr, sentinelRef);

	StrBuf sb = { buffer, bufferSize, 0, false };
	BufAdd(sb, "[", 1);
	bool first = true;
	for (uint16 i = 0; i < 65535; i++)
	{
		RawConCommandRef ref = { i, 0 };
		void* data = getCmdData(icvarPtr, ref);
		if (!data || data == sentinel) continue;
		if ((uintptr_t)data < 0x10000) break; // invalid pointer range

		const char* name = PeekStr(data);
		const char* desc = PeekStr((uint8_t*)data + 8);
		uint64 flags = *(uint64*)((uint8_t*)data + 0x10);

		int checkpoint = sb.len;
		if (!first) BufAdd(sb, ",", 1); first = false;
		BufAdd(sb, "{\"name\":\"", 9); BufJsonStr(sb, name ? name : "?");
		BufFmt(sb, "\",\"flags\":%llu,\"desc\":\"", flags);
		BufJsonStr(sb, desc ? desc : "");
		BufAdd(sb, "\"}", 2);
		if (sb.overflow) { sb.len = checkpoint; sb.overflow = false; break; }
	}
	BufAdd(sb, "]", 1);
	return sb.len;
}

EXPORT int UnlockAllCommands(void* icvarPtr)
{
	if (!icvarPtr) return 0;
	constexpr uint64 kMask = (1ULL << 4) | (1ULL << 1) | (1ULL << 32); // HIDDEN|DEVONLY|DEFENSIVE
	auto** vt = *(void***)icvarPtr;
	auto getCmdData = (ICvar_GetConCommandData_t)vt[46];
	RawConCommandRef sentinelRef = { 0xFFFF, 0 };
	void* sentinel = getCmdData(icvarPtr, sentinelRef);
	int unlocked = 0;
	for (uint16 i = 0; i < 65535; i++) {
		RawConCommandRef ref = { i, 0 };
		void* data = getCmdData(icvarPtr, ref);
		if (!data || data == sentinel || (uintptr_t)data < 0x10000) break;
		uint64& flags = *(uint64*)((uint8_t*)data + 0x10); // ConCommandData: m_nFlags at +0x10
		uint64 before = flags;
		flags &= ~kMask;
		if (flags != before) unlocked++;
	}
	return unlocked;
}

EXPORT int UnlockAllConVars(void* icvarPtr)
{
	if (!icvarPtr) return 0;
	constexpr uint64 kMask = (1ULL << 4) | (1ULL << 1) | (1ULL << 32);
	auto** vt = *(void***)icvarPtr;
	auto getData = (ICvar_GetConVarData_t)vt[43];
	int unlocked = 0;
	for (uint16 i = 0; i < 65535; i++) {
		RawConVarRef ref = { i };
		void* data = getData(icvarPtr, ref);
		if (!data) break;
		uint64& flags = *(uint64*)((uint8_t*)data + 0x30); // ConVarData: m_nFlags at +0x30
		uint64 before = flags;
		flags &= ~kMask;
		if (flags != before) unlocked++;
	}
	return unlocked;
}

// ============ String table full iteration ============
// INetworkStringTableContainer inherits IAppSystem (11 virtuals: dtor + 10 methods).
// INetworkStringTableContainer own vtable layout (0-indexed, after IAppSystem):
//   [0]  = dtor (virtual ~INetworkStringTableContainer)
//   [1]  = IAppSystem::Connect
//   [2]  = IAppSystem::Disconnect
//   [3]  = IAppSystem::QueryInterface
//   [4]  = IAppSystem::Init
//   [5]  = IAppSystem::Shutdown
//   [6]  = IAppSystem::PreShutdown
//   [7]  = IAppSystem::GetDependencies
//   [8]  = IAppSystem::GetTier
//   [9]  = IAppSystem::Reconnect
//   [10] = IAppSystem::IsSingleton
//   [11] = IAppSystem::GetBuildType
//   [12] = INetworkStringTableContainer::~INetworkStringTableContainer (second dtor slot on MSVC)
//   [13] = CreateStringTable
//   [14] = RemoveAllTables
//   [15] = FindTable
//   [16] = GetTable       <-- was incorrectly vt[10]
//   [17] = GetNumTables   <-- was incorrectly vt[11]
//
// INetworkStringTable vtable layout (0-indexed):
//   [0]  = ~INetworkStringTable (dtor)
//   [1]  = GetTableName
//   [2]  = GetTableId
//   [3]  = GetNumStrings
//   [4]  = SetTick
//   [5]  = GetTick
//   [6]  = ChangedBetweenTicks
//   [7]  = AddString
//   [8]  = GetString      <-- was incorrectly tv[3]
//   [9]  = SetStringUserData
//   [10] = GetStringUserData
//   [11] = FindStringIndex
//
// NOTE: These functions are kept for completeness but the C# layer uses Core.StringTable
// API directly (which calls SwiftlyS2's own INetworkStringTable bindings) and no longer
// routes through this native DLL for StringTable enumeration.
EXPORT int EnumerateStringTables(void* containerPtr, char* buffer, int bufferSize)
{
	if (!containerPtr || !buffer || bufferSize < 128) return 0;
	auto** vt = *(void***)containerPtr;
	typedef void* (*GetTable_t)(void*, int);
	typedef int (*GetNumTables_t)(void*);
	auto getTable = (GetTable_t)vt[16];    // INetworkStringTableContainer::GetTable (corrected from 10)
	auto getNum   = (GetNumTables_t)vt[17]; // INetworkStringTableContainer::GetNumTables (corrected from 11)
	int numTables = getNum ? getNum(containerPtr) : 0;

	StrBuf sb = { buffer, bufferSize, 0, false };
	BufAdd(sb, "[", 1);
	bool first = true;
	for (int i = 0; i < numTables; i++) {
		void* table = getTable(containerPtr, i);
		if (!table) continue;
		auto** tv = *(void***)table;
		typedef int (*GetId_t)(void*);
		typedef const char* (*GetName_t)(void*);
		typedef int (*GetCount_t)(void*);
		const char* name = ((GetName_t)tv[1])(table);   // GetTableName
		int id           = ((GetId_t)  tv[2])(table);   // GetTableId
		int count        = ((GetCount_t)tv[3])(table);  // GetNumStrings

		int checkpoint = sb.len;
		if (!first) BufAdd(sb, ",", 1); first = false;
		BufFmt(sb, "{\"id\":%d,\"name\":\"", id); BufJsonStr(sb, name ? name : "?");
		BufFmt(sb, "\",\"numStrings\":%d}", count);
		if (sb.overflow) { sb.len = checkpoint; sb.overflow = false; break; }
	}
	BufAdd(sb, "]", 1);
	return sb.len;
}

EXPORT int GetTableStrings(void* containerPtr, int tableIndex, char* buffer, int bufferSize)
{
	if (!containerPtr || !buffer || bufferSize < 128) { snprintf(buffer, bufferSize, "[]"); return 2; }
	auto** vt = *(void***)containerPtr;
	typedef void* (*GetTable_t)(void*, int);
	auto getTable = (GetTable_t)vt[16]; // corrected from 10
	void* table = getTable(containerPtr, tableIndex);
	if (!table) { snprintf(buffer, bufferSize, "[]"); return 2; }

	auto** tv = *(void***)table;
	typedef const char* (*GetStr_t)(void*, int);
	typedef int (*GetCount_t)(void*);
	auto getStr = (GetStr_t)tv[8];          // GetString (corrected from 3; was calling SetTick!)
	int count   = ((GetCount_t)tv[3])(table); // GetNumStrings

	StrBuf sb = { buffer, bufferSize, 0, false };
	BufAdd(sb, "[", 1);
	bool first = true;
	for (int i = 0; i < count; i++) {
		const char* s = getStr(table, i);
		if (!s) continue;
		int checkpoint = sb.len;
		if (!first) BufAdd(sb, ",", 1); first = false;
		BufAdd(sb, "\"", 1); BufJsonStr(sb, s); BufAdd(sb, "\"", 1);
		if (sb.overflow) { sb.len = checkpoint; sb.overflow = false; break; }
	}
	BufAdd(sb, "]", 1);
	return sb.len;
}

// ============ Entity schema field walker (adapted from original CS2ServerGUI) ============

// Read value for builtin types (based on original DumpBuiltinValue)
static void FormatBuiltin(void* addr, CSchemaType_Builtin* pType, char* out, int outSize) {
	switch (pType->m_eBuiltinType) {
	case SCHEMA_BUILTIN_TYPE_BOOL: snprintf(out, outSize, "%s", PeekI32(addr) ? "true" : "false"); return;
	case SCHEMA_BUILTIN_TYPE_CHAR: snprintf(out, outSize, "%d", (int)*(int8*)addr); return;
	case SCHEMA_BUILTIN_TYPE_INT8: snprintf(out, outSize, "%d", (int)*(int8*)addr); return;
	case SCHEMA_BUILTIN_TYPE_UINT8: snprintf(out, outSize, "%u", (unsigned)*(uint8*)addr); return;
	case SCHEMA_BUILTIN_TYPE_INT16: snprintf(out, outSize, "%d", (int)*(int16*)addr); return;
	case SCHEMA_BUILTIN_TYPE_UINT16: snprintf(out, outSize, "%u", (unsigned)*(uint16*)addr); return;
	case SCHEMA_BUILTIN_TYPE_INT32: snprintf(out, outSize, "%d", PeekI32(addr)); return;
	case SCHEMA_BUILTIN_TYPE_UINT32: snprintf(out, outSize, "%u", PeekU32(addr)); return;
	case SCHEMA_BUILTIN_TYPE_INT64: snprintf(out, outSize, "%lld", PeekI64(addr)); return;
	case SCHEMA_BUILTIN_TYPE_UINT64: { unsigned long long v; memcpy(&v, addr, 8); snprintf(out, outSize, "%llu", v); return; }
	case SCHEMA_BUILTIN_TYPE_FLOAT32: snprintf(out, outSize, "%f", (double)PeekF32(addr)); return;
	case SCHEMA_BUILTIN_TYPE_FLOAT64: { double v; memcpy(&v, addr, 8); snprintf(out, outSize, "%g", v); return; }
	default: snprintf(out, outSize, "?(builtin)"); return;
	}
}

// Read value for atomic types (based on original DumpAtomicBasicValue / DumpAtomicTValue)
static const char* FormatAtomic(void* addr, CSchemaType_Atomic* pType, char* tmp, int tmpSize) {
	if (!pType->m_pAtomicInfo) return "?(atomic)";
	const char* name = pType->m_pAtomicInfo->m_pszName;
	if (!name) return "?(atomic)";

	// Vector types: read float triplets/quads
	if (!strcmp(name, "Vector")) { float* v = (float*)addr; snprintf(tmp, tmpSize, "%f %f %f", v[0], v[1], v[2]); return tmp; }
	if (!strcmp(name, "Vector2D")) { float* v = (float*)addr; snprintf(tmp, tmpSize, "%f %f", v[0], v[1]); return tmp; }
	if (!strcmp(name, "Vector4D")) { float* v = (float*)addr; snprintf(tmp, tmpSize, "%f %f %f %f", v[0], v[1], v[2], v[3]); return tmp; }
	if (!strcmp(name, "QAngle")) { float* v = (float*)addr; snprintf(tmp, tmpSize, "%f %f %f", v[0], v[1], v[2]); return tmp; }
	// Color: bytes in RGBA order
	if (!strcmp(name, "Color")) { uint8* c = (uint8*)addr; snprintf(tmp, tmpSize, "%d %d %d %d", c[0], c[1], c[2], c[3]); return tmp; }
	// CUtlString: first member is char* pointer
	if (!strcmp(name, "CUtlString")) { const char* s = PeekStr(addr); snprintf(tmp, tmpSize, "\"%s\"", s ? s : ""); return tmp; }
	// CUtlSymbolLarge: first member is const char* String pointer or identifier
	if (!strcmp(name, "CUtlSymbolLarge") || !strcmp(name, "CUtlStringSymbolLarge")) {
		const char* s = PeekStr(addr);
		// CUtlSymbolLarge has m_String (char[256]) at offset 0 if it's a global, or pointer
		snprintf(tmp, tmpSize, "\"%s\"", s ? s : "");
		return tmp;
	}
	// float, double
	if (!strcmp(name, "float32")) { snprintf(tmp, tmpSize, "%f", (double)PeekF32(addr)); return tmp; }
	if (!strcmp(name, "float64")) { double v; memcpy(&v, addr, 8); snprintf(tmp, tmpSize, "%g", v); return tmp; }
	// int types
	if (!strcmp(name, "int32")) { snprintf(tmp, tmpSize, "%d", PeekI32(addr)); return tmp; }
	if (!strcmp(name, "uint32")) { snprintf(tmp, tmpSize, "%u", PeekU32(addr)); return tmp; }
	if (!strcmp(name, "int64")) { snprintf(tmp, tmpSize, "%lld", PeekI64(addr)); return tmp; }
	if (!strcmp(name, "uint64")) { unsigned long long v; memcpy(&v, addr, 8); snprintf(tmp, tmpSize, "%llu", v); return tmp; }
	if (!strcmp(name, "bool")) { snprintf(tmp, tmpSize, "%s", PeekI32(addr) ? "true" : "false"); return tmp; }
	// CEntityIndex: wraps an int
	if (!strcmp(name, "CEntityIndex")) { snprintf(tmp, tmpSize, "#%d", PeekI32(addr)); return tmp; }
	// CEntityHandle: single uint32 m_Index at offset 0, encodes entry index in low 14 bits
	// and serial number in high 18 bits. Report the full raw value.
	if (!strcmp(name, "CEntityHandle")) {
		unsigned raw = PeekU32(addr); // m_Index is at +0, NOT +4
		snprintf(tmp, tmpSize, "#%u (entry=%u serial=%u)", raw, raw & 0x3FFF, raw >> 14);
		return tmp;
	}
	// CUtlStringToken: first member is uint32 hash
	if (!strcmp(name, "CUtlStringToken")) { snprintf(tmp, tmpSize, "hash=%u", PeekU32(addr)); return tmp; }
	// CNetworkedQuantizedFloat: first member is float value
	if (!strcmp(name, "CNetworkedQuantizedFloat")) { snprintf(tmp, tmpSize, "%f", (double)PeekF32(addr)); return tmp; }
	// CHandle: same layout as CEntityHandle — single uint32 m_Index at offset 0
	if (!strcmp(name, "CHandle")) {
		unsigned raw = PeekU32(addr); // m_Index at +0
		snprintf(tmp, tmpSize, "#%u (entry=%u serial=%u)", raw, raw & 0x3FFF, raw >> 14);
		return tmp;
	}

	snprintf(tmp, tmpSize, "?(%s)", name);
	return tmp;
}

static const char* GetTypeName(CSchemaType* pType) {
	auto cat = pType->m_eTypeCategory;
	auto atom = pType->m_eAtomicCategory;
	if (cat == SCHEMA_TYPE_DECLARED_CLASS) {
		auto* dc = (CSchemaType_DeclaredClass*)pType;
		return dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class";
	}
	if (cat == SCHEMA_TYPE_POINTER) { return "ptr"; }
	if (cat == SCHEMA_TYPE_ATOMIC) {
		if (atom == SCHEMA_ATOMIC_COLLECTION_OF_T) return "CUtlVector";
		if (atom == SCHEMA_ATOMIC_T) return "CHandle";
		auto* at = (CSchemaType_Atomic*)pType;
		return at->m_pAtomicInfo ? at->m_pAtomicInfo->m_pszName : "atomic";
	}
	if (cat == SCHEMA_TYPE_FIXED_ARRAY) return "fixedarray";
	if (cat == SCHEMA_TYPE_BUILTIN) {
		switch (((CSchemaType_Builtin*)pType)->m_eBuiltinType) {
		case SCHEMA_BUILTIN_TYPE_BOOL: return "bool";
		case SCHEMA_BUILTIN_TYPE_CHAR: case SCHEMA_BUILTIN_TYPE_INT8: return "int8";
		case SCHEMA_BUILTIN_TYPE_UINT8: return "uint8";
		case SCHEMA_BUILTIN_TYPE_INT16: return "int16";
		case SCHEMA_BUILTIN_TYPE_UINT16: return "uint16";
		case SCHEMA_BUILTIN_TYPE_INT32: return "int32";
		case SCHEMA_BUILTIN_TYPE_UINT32: return "uint32";
		case SCHEMA_BUILTIN_TYPE_INT64: return "int64";
		case SCHEMA_BUILTIN_TYPE_UINT64: return "uint64";
		case SCHEMA_BUILTIN_TYPE_FLOAT32: return "float";
		case SCHEMA_BUILTIN_TYPE_FLOAT64: return "double";
		default: return "builtin";
		}
	}
	if (cat == SCHEMA_TYPE_DECLARED_ENUM) return "enum";
	return "?";
}

static void FormatFieldValue(void* addr, CSchemaType* pType, bool* isNested, char* out, int outSize) {
	if (!addr) { snprintf(out, outSize, "[null]"); return; }
	auto cat = pType->m_eTypeCategory;
	auto atom = pType->m_eAtomicCategory;

	if (cat == SCHEMA_TYPE_BUILTIN) { FormatBuiltin(addr, (CSchemaType_Builtin*)pType, out, outSize); return; }
	if (cat == SCHEMA_TYPE_POINTER) { void* p = PeekPtr(addr); snprintf(out, outSize, p ? "0x%p" : "nullptr", p); return; }
	if (cat == SCHEMA_TYPE_FIXED_ARRAY) {
		auto* fa = (CSchemaType_FixedArray*)pType;
		if (fa->m_pElementType->m_eTypeCategory == SCHEMA_TYPE_BUILTIN &&
			((CSchemaType_Builtin*)fa->m_pElementType)->m_eBuiltinType == SCHEMA_BUILTIN_TYPE_CHAR) {
			snprintf(out, outSize, "\"%s\"", (char*)addr); return;
		}
		*isNested = true; return;
	}
	if (cat == SCHEMA_TYPE_ATOMIC) {
		if (atom == SCHEMA_ATOMIC_PLAIN) { snprintf(out, outSize, "%s", FormatAtomic(addr, (CSchemaType_Atomic*)pType, out, outSize)); return; }
		if (atom == SCHEMA_ATOMIC_T) { snprintf(out, outSize, "%s", FormatAtomic(addr, (CSchemaType_Atomic*)pType, out, outSize)); return; }
	}
	if (cat == SCHEMA_TYPE_DECLARED_CLASS) {
		auto* dc = (CSchemaType_DeclaredClass*)pType;
		snprintf(out, outSize, "%s", dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class");
		*isNested = true; return;
	}
	if (cat == SCHEMA_TYPE_DECLARED_ENUM) {
		auto* de = (CSchemaType_DeclaredEnum*)pType;
		if (de->m_pEnumInfo) {
			auto* ei = de->m_pEnumInfo;
			for (int i = 0; i < ei->m_nEnumeratorCount; i++) {
				auto& en = ei->m_pEnumerators[i];
				int64 val = ei->m_nSize == 8 ? *(int64*)addr : ei->m_nSize == 4 ? *(int32*)addr : ei->m_nSize == 2 ? *(int16*)addr : *(int8*)addr;
				if (en.m_nValue == val) { snprintf(out, outSize, "%s", en.m_pszName); return; }
			}
		}
		snprintf(out, outSize, "%d", PeekI32(addr)); return;
	}
}

// Forward declarations for mutual recursion
static void DumpSchemaRecurse(void* pEntity, CSchemaClassInfo* pSchema, StrBuf& out, int depth);

// Helper: dump schema fields for a given type (handles DECLARED_CLASS + base classes)
static void DumpSchemaForType(void* addr, CSchemaType* pType, StrBuf& out, int depth) {
	if (!pType || out.overflow) return;
	if (pType->m_eTypeCategory == SCHEMA_TYPE_DECLARED_CLASS) {
		auto* dc = (CSchemaType_DeclaredClass*)pType;
		if (dc->m_pClassInfo) {
			DumpSchemaRecurse(addr, dc->m_pClassInfo, out, depth);
			for (int b = 0; b < dc->m_pClassInfo->m_nBaseClassCount; b++)
				DumpSchemaRecurse(addr, dc->m_pClassInfo->m_pBaseClasses[b].m_pClass, out, depth);
		}
	}
}

// Helper: write children array for a nested element, or [] if not nested
static void DumpElementChildren(void* elem, CSchemaType* pType, bool isNested, StrBuf& out, int depth) {
	if (!isNested || depth >= 4) {
		BufAdd(out, "[]", 2);
		return;
	}
	BufAdd(out, "[", 1);
	int kidsBefore = out.len;
	DumpSchemaForType(elem, pType, out, depth);
	if (out.len == kidsBefore) BufAdd(out, "]", 1);
	else { if (out.buf[out.len - 1] == ',') out.len--; BufAdd(out, "]", 1); }
}

static void DumpSchemaRecurse(void* pEntity, CSchemaClassInfo* pSchema, StrBuf& out, int depth) {
	if (!pEntity || !pSchema || depth > 4) return;

	for (int i = 0; i < pSchema->m_nFieldCount; i++) {
		if (out.overflow) break; // stop if already full from a previous entry

		auto& field = pSchema->m_pFields[i];
		void* fieldPtr = (uint8*)pEntity + field.m_nSingleInheritanceOffset;
		auto* pType = field.m_pType;
		if (!pType) continue;

		const char* typeName = GetTypeName(pType);
		char valueStr[256] = {};
		bool isNested = false;
		FormatFieldValue(fieldPtr, pType, &isNested, valueStr, sizeof(valueStr));

		int checkpoint = out.len;

		BufAdd(out, "{\"name\":\"", 9); BufJsonStr(out, field.m_pszName);
		BufAdd(out, "\",\"type\":\"", 10); BufJsonStr(out, typeName);
		BufFmt(out, "\",\"offset\":%d,\"value\":\"", field.m_nSingleInheritanceOffset);
		BufJsonStr(out, valueStr);
		BufAdd(out, "\",\"children\":", 13);

		if (out.overflow) { out.len = checkpoint; out.overflow = false; break; }

		if (isNested && depth < 4) {
			BufAdd(out, "[", 1);
			int kidsBefore = out.len;
			auto cat = pType->m_eTypeCategory;
			auto atom = pType->m_eAtomicCategory;

			if (cat == SCHEMA_TYPE_DECLARED_CLASS) {
				DumpSchemaForType(fieldPtr, pType, out, depth + 1);
			} else if (cat == SCHEMA_TYPE_ATOMIC && atom == SCHEMA_ATOMIC_COLLECTION_OF_T) {
				auto* col = (CSchemaType_Atomic_CollectionOfT*)pType;
				int count = (int)(intptr_t)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_COUNT, fieldPtr, 0, 0);
				for (int ei = 0; ei < count && ei < 50; ei++) {
					if (out.overflow) break;
					void* elem = (void*)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_ELEMENT_CONST, fieldPtr, ei, 0);
					char ev[256] = {}, en[16]; snprintf(en, 16, "[%d]", ei);
					bool nest = false;
					int ckpt2 = out.len;
					FormatFieldValue(elem, col->m_pTemplateType, &nest, ev, sizeof(ev));
					BufAdd(out, "{\"name\":\"", 9); BufJsonStr(out, en);
					BufAdd(out, "\",\"type\":\"elem\",\"offset\":0,\"value\":\"", 35);
					BufJsonStr(out, ev);
					BufAdd(out, "\",\"children\":", 13);
					DumpElementChildren(elem, col->m_pTemplateType, nest, out, depth + 1);
					BufAdd(out, "},", 2);
					if (out.overflow) { out.len = ckpt2; out.overflow = false; break; }
				}
			} else if (cat == SCHEMA_TYPE_FIXED_ARRAY) {
				auto* fa = (CSchemaType_FixedArray*)pType;
				for (int ei = 0; ei < fa->m_nElementCount && ei < 50; ei++) {
					if (out.overflow) break;
					void* elem = (uint8*)fieldPtr + fa->m_nElementSize * ei;
					char ev[256] = {}, en[16]; snprintf(en, 16, "[%d]", ei);
					bool nest = false;
					int ckpt2 = out.len;
					FormatFieldValue(elem, fa->m_pElementType, &nest, ev, sizeof(ev));
					BufAdd(out, "{\"name\":\"", 9); BufJsonStr(out, en);
					BufFmt(out, "\",\"type\":\"elem\",\"offset\":%d,\"value\":\"", (int)(fa->m_nElementSize * ei));
					BufJsonStr(out, ev);
					BufAdd(out, "\",\"children\":", 13);
					DumpElementChildren(elem, fa->m_pElementType, nest, out, depth + 1);
					BufAdd(out, "},", 2);
					if (out.overflow) { out.len = ckpt2; out.overflow = false; break; }
				}
			}
			if (out.len == kidsBefore) BufAdd(out, "]", 1);
			else { if (out.buf[out.len - 1] == ',') out.len--; BufAdd(out, "]", 1); }
		} else {
			BufAdd(out, "[]", 2);
		}
		BufAdd(out, "},", 2);

		if (out.overflow) { out.len = checkpoint; out.overflow = false; break; }
	}

	for (int i = 0; i < pSchema->m_nBaseClassCount; i++)
		DumpSchemaRecurse(pEntity, pSchema->m_pBaseClasses[i].m_pClass, out, depth);
}

EXPORT int GetEntitySchemaFields(void* entityPtr, const char* className, void* schemaSystemPtr, char* buffer, int bufferSize)
{
	if (!entityPtr || !buffer || bufferSize < 256) return 0;

	CSchemaClassInfo* pSchema = nullptr;

	// Primary: use the SchemaSystem pointer provided by the caller (obtained via SwiftlyS2 GetInterfaceByName)
	if (className && className[0] && schemaSystemPtr)
	{
		auto* pSchemaSystem = (ISchemaSystem*)schemaSystemPtr;
		auto* scope = pSchemaSystem->FindTypeScopeForModule("server.dll");
		if (scope)
			pSchema = scope->FindDeclaredClass(className).Get();
	}

	// Fallback: try Schema_DynamicBinding vtable call directly on entity
	if (!pSchema)
	{
		auto* entity = (CEntityInstance*)entityPtr;
		auto schemaPtr = entity->Schema_DynamicBinding();
		pSchema = schemaPtr.Get();
	}

	if (!pSchema) { int n = snprintf(buffer, bufferSize, "[]"); return n; }

	StrBuf sb = { buffer, bufferSize, 0, false };
	BufAdd(sb, "[", 1);
	DumpSchemaRecurse(entityPtr, pSchema, sb, 0);
	if (sb.len > 1 && sb.buf[sb.len - 1] == ',') sb.len--;
	BufAdd(sb, "]", 1);
	return sb.len;
}

} // extern "C"
