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
struct StrBuf { char* buf; int cap; int len; };
static void BufAdd(StrBuf& b, const char* s, int n) {
	int c = n; if (b.len + c >= b.cap) c = b.cap - b.len - 1;
	if (c > 0) { memcpy(b.buf + b.len, s, c); b.len += c; b.buf[b.len] = 0; }
}
static void BufFmt(StrBuf& b, const char* fmt, ...) {
	va_list args; va_start(args, fmt);
	int n = vsnprintf(b.buf + b.len, b.cap - b.len, fmt, args);
	va_end(args);
	if (n > 0) { b.len += (n < b.cap - b.len ? n : b.cap - b.len - 1); b.buf[b.len] = 0; }
}
static void BufJsonStr(StrBuf& b, const char* s) {
	if (!s) { BufAdd(b, "null", 4); return; }
	for (; *s; s++) { if (*s == '"' || *s == '\\') BufAdd(b, "\\", 1); BufAdd(b, s, 1); }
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

	if (msgId == 17) {
		auto* msg = pData->ToPB<CCLCMsg_Move>();
		if (msg && msg->has_data()) {
			CSGOUserCmdPB userCmd;
			userCmd.ParseFromArray(msg->data().data(), msg->data().size());
			strncpy(dataBuf, userCmd.DebugString().c_str(), 4095);
		}
	} else {
		snprintf(dataBuf, 4095, "[msgId=%d]", msgId);
	}

	char senderBuf[128] = {};
	void* namePtr = *(void**)((uint8_t*)pNetChan + 64);
	if (namePtr) strncpy(senderBuf, (const char*)namePtr, 127);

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

// ConVarData layout (offsets from s2sdk)
// 0x00: m_pszName, 0x08: m_pszHelpString, 0x10: m_nFlags, then type-specific data
// For simplicity, get name/help/flags via virtual method equivalents

EXPORT int EnumerateAllConVars(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<128) return 0;
	auto** vt = *(void***)icvarPtr;
	auto getData = (ICvar_GetConVarData_t)vt[35]; // GetConVarData idx

	StrBuf sb = { buffer, bufferSize, 0 };
	BufAdd(sb, "[", 1);
	bool first = true;
	for (uint16 i = 0; i < 65535; i++)
	{
		RawConVarRef ref = { i };
		void* data = getData(icvarPtr, ref);
		if (!data) break; // sentinel

		const char* name = PeekStr(data);
		const char* desc = PeekStr((uint8_t*)data + 8);
		uint64 flags = *(uint64*)((uint8_t*)data + 0x10);
		int type = *(int*)((uint8_t*)data + 0x20); // m_eVarType (after m_nFlags + padding)

		// Type name from type enum
		const char* typeName = "?";
		switch (type) { case 0: typeName="bool"; break; case 1: typeName="int16"; break; case 2: typeName="uint16"; break; case 3: typeName="int32"; break; case 4: typeName="uint32"; break; case 5: typeName="int64"; break; case 6: typeName="uint64"; break; case 7: typeName="float32"; break; case 8: typeName="float64"; break; case 9: typeName="string"; break; case 10: typeName="color"; break; case 11: typeName="vector2"; break; case 12: typeName="vector3"; break; case 13: typeName="vector4"; break; case 14: typeName="qangle"; break; default: break; }

		if (!first) BufAdd(sb, ",", 1); first = false;
		BufFmt(sb, "{\"name\":\"%s\",\"type\":\"%s\",\"default\":\"\",\"flags\":%llu,\"desc\":\"%s\"}",
			name ? name : "?", typeName, flags, desc ? desc : "");
		if (sb.len >= sb.cap - 256) break;
	}
	BufAdd(sb, "]", 1);
	return sb.len;
}

EXPORT int EnumerateAllCommands(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<128) return 0;
	auto** vt = *(void***)icvarPtr;
	auto getCmdData = (ICvar_GetConCommandData_t)vt[39]; // GetConCommandData idx

	// Get sentinel
	RawConCommandRef sentinelRef = { 0xFFFF, 0 };
	void* sentinel = getCmdData(icvarPtr, sentinelRef);

	StrBuf sb = { buffer, bufferSize, 0 };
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

		if (!first) BufAdd(sb, ",", 1); first = false;
		BufFmt(sb, "{\"name\":\"%s\",\"flags\":%llu,\"desc\":\"%s\"}",
			name ? name : "?", flags, desc ? desc : "");
		if (sb.len >= sb.cap - 256) break;
	}
	BufAdd(sb, "]", 1);
	return sb.len;
}

EXPORT int UnlockAllCommands(void* icvarPtr)
{
	if (!icvarPtr) return 0;
	constexpr uint64 kMask = (1ULL << 4) | (1ULL << 1) | (1ULL << 32); // HIDDEN|DEVONLY|DEFENSIVE
	auto** vt = *(void***)icvarPtr;
	auto getCmdData = (ICvar_GetConCommandData_t)vt[39];
	RawConCommandRef sentinelRef = { 0xFFFF, 0 };
	void* sentinel = getCmdData(icvarPtr, sentinelRef);
	int unlocked = 0;
	for (uint16 i = 0; i < 65535; i++) {
		RawConCommandRef ref = { i, 0 };
		void* data = getCmdData(icvarPtr, ref);
		if (!data || data == sentinel || (uintptr_t)data < 0x10000) break;
		uint64& flags = *(uint64*)((uint8_t*)data + 0x10);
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
	auto getData = (ICvar_GetConVarData_t)vt[35];
	int unlocked = 0;
	for (uint16 i = 0; i < 65535; i++) {
		RawConVarRef ref = { i };
		void* data = getData(icvarPtr, ref);
		if (!data) break;
		uint64& flags = *(uint64*)((uint8_t*)data + 0x10);
		uint64 before = flags;
		flags &= ~kMask;
		if (flags != before) unlocked++;
	}
	return unlocked;
}

// ============ String table full iteration ============
EXPORT int EnumerateStringTables(void* containerPtr, char* buffer, int bufferSize)
{
	if (!containerPtr || !buffer || bufferSize < 128) return 0;
	auto** vt = *(void***)containerPtr;
	typedef void* (*GetTable_t)(void*, int);
	typedef int (*GetNumTables_t)(void*);
	auto getTable = (GetTable_t)vt[10];   // INetworkStringTableContainer::GetTable
	auto numTables = (GetNumTables_t)vt[11] ? ((GetNumTables_t)vt[11])(containerPtr) : 0;

	StrBuf sb = { buffer, bufferSize, 0 };
	BufAdd(sb, "[", 1);
	bool first = true;
	for (int i = 0; i < numTables; i++) {
		void* table = getTable(containerPtr, i);
		if (!table) continue;
		auto** tv = *(void***)table;
		typedef int (*GetId_t)(void*);
		typedef const char* (*GetName_t)(void*);
		typedef int (*GetCount_t)(void*);
		int id = ((GetId_t)tv[1])(table);
		const char* name = ((GetName_t)tv[0])(table);
		int count = ((GetCount_t)tv[2])(table);

		if (!first) BufAdd(sb, ",", 1); first = false;
		BufFmt(sb, "{\"id\":%d,\"name\":\"%s\",\"numStrings\":%d}", id, name ? name : "?", count);
		if (sb.len >= sb.cap - 128) break;
	}
	BufAdd(sb, "]", 1);
	return sb.len;
}

EXPORT int GetTableStrings(void* containerPtr, int tableIndex, char* buffer, int bufferSize)
{
	if (!containerPtr || !buffer || bufferSize < 128) { snprintf(buffer, bufferSize, "[]"); return 2; }
	auto** vt = *(void***)containerPtr;
	typedef void* (*GetTable_t)(void*, int);
	auto getTable = (GetTable_t)vt[10];
	void* table = getTable(containerPtr, tableIndex);
	if (!table) { snprintf(buffer, bufferSize, "[]"); return 2; }

	auto** tv = *(void***)table;
	typedef const char* (*GetStr_t)(void*, int);
	typedef int (*GetCount_t)(void*);
	auto getStr = (GetStr_t)tv[3];
	int count = ((GetCount_t)tv[2])(table);

	StrBuf sb = { buffer, bufferSize, 0 };
	BufAdd(sb, "[", 1);
	bool first = true;
	for (int i = 0; i < count && sb.len < sb.cap - 256; i++) {
		const char* s = getStr(table, i);
		if (!s) continue;
		if (!first) BufAdd(sb, ",", 1); first = false;
		BufAdd(sb, "\"", 1); BufJsonStr(sb, s); BufAdd(sb, "\"", 1);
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
	// CEntityHandle: has GetEntryIndex inline, but we can read raw
	if (!strcmp(name, "CEntityHandle")) {
		unsigned entry = PeekU32((uint8*)addr + 4); snprintf(tmp, tmpSize, "#%u", entry); return tmp;
	}
	// CUtlStringToken: first member is uint32 hash
	if (!strcmp(name, "CUtlStringToken")) { snprintf(tmp, tmpSize, "hash=%u", PeekU32(addr)); return tmp; }
	// CNetworkedQuantizedFloat: first member is float value
	if (!strcmp(name, "CNetworkedQuantizedFloat")) { snprintf(tmp, tmpSize, "%f", (double)PeekF32(addr)); return tmp; }
	// CHandle: similar to CEntityHandle
	if (!strcmp(name, "CHandle")) {
		unsigned entry = PeekU32((uint8*)addr + 4); snprintf(tmp, tmpSize, "#%u", entry); return tmp;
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

static void DumpSchemaRecurse(void* pEntity, CSchemaClassInfo* pSchema, StrBuf& out, int depth) {
	if (!pEntity || !pSchema || depth > 4 || out.len >= out.cap - 512) return;

	for (int i = 0; i < pSchema->m_nFieldCount; i++) {
		if (out.len >= out.cap - 256) break;
		auto& field = pSchema->m_pFields[i];
		void* fieldPtr = (uint8*)pEntity + field.m_nSingleInheritanceOffset;
		auto* pType = field.m_pType;
		if (!pType) continue;

		const char* typeName = GetTypeName(pType);
		char valueStr[256] = {};
		bool isNested = false;
		FormatFieldValue(fieldPtr, pType, &isNested, valueStr, sizeof(valueStr));

		BufFmt(out, "{\"name\":\"%s\",\"type\":\"%s\",\"offset\":%d,\"value\":\"", field.m_pszName, typeName, field.m_nSingleInheritanceOffset);
		BufJsonStr(out, valueStr);
		BufAdd(out, "\",\"children\":", 12);

		if (isNested && depth < 4) {
			BufAdd(out, "[", 1);
			int kidsBefore = out.len;
			auto cat = pType->m_eTypeCategory;
			auto atom = pType->m_eAtomicCategory;

			if (cat == SCHEMA_TYPE_DECLARED_CLASS) {
				auto* dc = (CSchemaType_DeclaredClass*)pType;
				if (dc->m_pClassInfo) {
					DumpSchemaRecurse(fieldPtr, dc->m_pClassInfo, out, depth + 1);
					for (int b = 0; b < dc->m_pClassInfo->m_nBaseClassCount; b++)
						DumpSchemaRecurse(fieldPtr, dc->m_pClassInfo->m_pBaseClasses[b].m_pClass, out, depth + 1);
				}
			} else if (cat == SCHEMA_TYPE_ATOMIC && atom == SCHEMA_ATOMIC_COLLECTION_OF_T) {
				auto* col = (CSchemaType_Atomic_CollectionOfT*)pType;
				int count = (int)(intptr_t)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_COUNT, fieldPtr, 0, 0);
				for (int ei = 0; ei < count && ei < 50 && out.len < out.cap - 256; ei++) {
					void* elem = (void*)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_ELEMENT_CONST, fieldPtr, ei, 0);
					char ev[256] = {}, en[16]; snprintf(en, 16, "[%d]", ei);
					bool nest = false;
					FormatFieldValue(elem, col->m_pTemplateType, &nest, ev, sizeof(ev));
					BufFmt(out, "{\"name\":\"%s\",\"type\":\"elem\",\"offset\":0,\"value\":\"", en);
					BufJsonStr(out, ev);
					BufAdd(out, "\",\"children\":[]},", 17);
				}
			} else if (cat == SCHEMA_TYPE_FIXED_ARRAY) {
				auto* fa = (CSchemaType_FixedArray*)pType;
				for (int ei = 0; ei < fa->m_nElementCount && ei < 50 && out.len < out.cap - 256; ei++) {
					void* elem = (uint8*)fieldPtr + fa->m_nElementSize * ei;
					char ev[256] = {}, en[16]; snprintf(en, 16, "[%d]", ei);
					bool nest = false;
					FormatFieldValue(elem, fa->m_pElementType, &nest, ev, sizeof(ev));
					BufFmt(out, "{\"name\":\"%s\",\"type\":\"elem\",\"offset\":%d,\"value\":\"", en, (int)(fa->m_nElementSize * ei));
					BufJsonStr(out, ev);
					BufAdd(out, "\",\"children\":[]},", 17);
				}
			}
			if (out.len == kidsBefore) BufAdd(out, "]", 1);
			else { if (out.buf[out.len - 1] == ',') out.len--; BufAdd(out, "]", 1); }
		} else {
			BufAdd(out, "[]", 2);
		}
		BufAdd(out, "},", 2);
	}

	for (int i = 0; i < pSchema->m_nBaseClassCount; i++)
		DumpSchemaRecurse(pEntity, pSchema->m_pBaseClasses[i].m_pClass, out, depth);
}

EXPORT int GetEntitySchemaFields(void* entityPtr, char* buffer, int bufferSize)
{
	if (!entityPtr || !buffer || bufferSize < 256) return 0;
	auto* entity = (CEntityInstance*)entityPtr;
	auto schemaPtr = entity->Schema_DynamicBinding();
	auto* pSchema = schemaPtr.Get();
	if (!pSchema) { int n = snprintf(buffer, bufferSize, "[]"); return n; }

	StrBuf sb = { buffer, bufferSize, 0 };
	BufAdd(sb, "[", 1);
	DumpSchemaRecurse(entity, pSchema, sb, 0);
	if (sb.len > 1 && sb.buf[sb.len - 1] == ',') sb.len--;
	BufAdd(sb, "]", 1);
	return sb.len;
}

} // extern "C"
