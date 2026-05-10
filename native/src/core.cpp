/**
 * CS2ServerGUI Native Companion DLL
 * Provides CServerSideClient vtable hooks with protobuf message content via s2sdk.
 * Native also handles full ICvar iteration and original-style unlock-all actions.
 */
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#define EXPORT __declspec(dllexport)

#include <cstdint>
#include <cstdio>
#include <cstring>

// s2sdk — only for net message parsing
#include <networksystem/inetworkmessages.h>
#include <tier1/utlstring.h>
#include <tier1/bitbuf.h>
#include <icvar.h>
#include <networkstringtabledefs.h>

// Protobuf for clc_Move
#include "netmessages.pb.h"
#include "usercmd.pb.h"
#include "cs_usercmd.pb.h"

#ifndef FCVAR_DEVELOPMENT_ONLY
#define FCVAR_DEVELOPMENT_ONLY (1ULL << 1)
#endif

extern "C" {

typedef void (*NetMsgCallback)(int direction, int msgId, const char* name, const char* data, int playerId, const char* senderName);

struct VTableHook { void* entry; void* original; DWORD oldProt; };
static VTableHook g_filterHook, g_sendHook;
static NetMsgCallback g_callback;
static bool g_installed;

// ============ Net message hooks (s2sdk types, same logic as original CS2ServerGUI) ============

static bool Hook_FilterMessage(void* pThis, void* pMsg, void* pNetChan)
{
	auto* pData = (CNetMessage*)pMsg;
	auto* info = pData->GetNetMessage()->GetNetMessageInfo();
	int msgId = info->m_MessageId;
	char nameBuf[128] = {}, dataBuf[4096] = {};

	strncpy(nameBuf, info->m_pBinding->GetName(), 127);

	if (msgId == 17) // clc_Move: parse CSGOUserCmdPB
	{
		auto* msg = pData->ToPB<CCLCMsg_Move>();
		if (msg && msg->has_data()) {
			CSGOUserCmdPB userCmd;
			userCmd.ParseFromArray(msg->data().data(), msg->data().size());
			strncpy(dataBuf, userCmd.DebugString().c_str(), 4095);
		}
	}
	else
	{
		CUtlString str;
		info->m_pBinding->ToString(pData, str);
		strncpy(dataBuf, str.String(), 4095);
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
	CUtlString str;
	info->m_pBinding->ToString(pData, str);
	strncpy(dataBuf, str.String(), 4095);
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

// ============ ConVar/Command full iteration (s2sdk ConVarRef/ConCommandRef, same as original) ============

EXPORT int EnumerateAllConVars(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<128) return 0;
	auto* icvar = (ICvar*)icvarPtr;
	int off = snprintf(buffer, bufferSize, "[");
	bool first = true;
	for (ConVarRefAbstract ref(ConVarRef((uint16)0)); ref.IsValidRef(); ref = ConVarRefAbstract(ConVarRef(ref.GetAccessIndex() + 1)))
	{
		if (!first) buffer[off++] = ','; first = false;
		CBufferStringN<512> defaultBuf;
		ref.GetDefaultAsString(defaultBuf);
		const char* def = defaultBuf.Get();
		const char* typeName = ref.TypeTraits() ? ref.TypeTraits()->m_TypeName : "unknown";
		off += snprintf(buffer + off, bufferSize - off,
			"{\"name\":\"%s\",\"type\":\"%s\",\"default\":\"%s\",\"flags\":%llu,\"desc\":\"%s\"}",
			ref.GetName() ? ref.GetName() : "?", typeName, def, ref.GetFlags(), ref.GetHelpText() ? ref.GetHelpText() : "");
		if (off >= bufferSize - 256) break;
	}
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

EXPORT int EnumerateAllCommands(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<128) return 0;
	auto* icvar = (ICvar*)icvarPtr;
	ConCommandData* sentinel = icvar->GetConCommandData(ConCommandRef());
	int off = snprintf(buffer, bufferSize, "[");
	bool first = true;
	for (ConCommandRef ref = ConCommandRef((uint16)0); ref.GetRawData() != sentinel; ref = ConCommandRef(ref.GetAccessIndex() + 1))
	{
		if (!first) buffer[off++] = ','; first = false;
		off += snprintf(buffer + off, bufferSize - off,
			"{\"name\":\"%s\",\"flags\":%llu,\"desc\":\"%s\"}",
			ref.GetName() ? ref.GetName() : "?", ref.GetFlags(), ref.GetHelpText() ? ref.GetHelpText() : "");
		if (off >= bufferSize - 256) break;
	}
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

EXPORT int UnlockAllCommands(void* icvarPtr)
{
	if (!icvarPtr) return 0;
	auto* icvar = (ICvar*)icvarPtr;
	ConCommandData* sentinel = icvar->GetConCommandData(ConCommandRef());
	constexpr uint64 kFlagsToRemove = FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE;
	int unlocked = 0;
	for (ConCommandRef ref = ConCommandRef((uint16)0); ref.GetRawData() != sentinel; ref = ConCommandRef(ref.GetAccessIndex() + 1))
	{
		const auto before = ref.GetFlags();
		ref.RemoveFlags(kFlagsToRemove);
		if (ref.GetFlags() != before)
			unlocked++;
	}
	return unlocked;
}

EXPORT int UnlockAllConVars(void* icvarPtr)
{
	if (!icvarPtr) return 0;
	constexpr uint64 kFlagsToRemove = FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE;
	int unlocked = 0;
	for (ConVarRefAbstract ref(ConVarRef((uint16)0)); ref.IsValidRef(); ref = ConVarRefAbstract(ConVarRef(ref.GetAccessIndex() + 1)))
	{
		const auto before = ref.GetFlags();
		ref.RemoveFlags(kFlagsToRemove);
		if (ref.GetFlags() != before)
			unlocked++;
	}
	return unlocked;
}

// ============ String table full iteration (same as original CS2ServerGUI) ============

EXPORT int EnumerateStringTables(void* containerPtr, char* buffer, int bufferSize)
{
	if (!containerPtr || !buffer || bufferSize < 128) return 0;
	auto* container = (INetworkStringTableContainer*)containerPtr;
	int off = snprintf(buffer, bufferSize, "[");
	bool first = true;
	int numTables = container->GetNumTables();
	for (int i = 0; i < numTables; i++)
	{
		auto* table = container->GetTable(i);
		if (!table) continue;
		if (!first) buffer[off++] = ','; first = false;
		off += snprintf(buffer + off, bufferSize - off,
			"{\"id\":%d,\"name\":\"%s\",\"numStrings\":%d}",
			table->GetTableId(), table->GetTableName(), table->GetNumStrings());
		if (off >= bufferSize - 256) break;
	}
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

EXPORT int GetTableStrings(void* containerPtr, int tableIndex, char* buffer, int bufferSize)
{
	if (!containerPtr || !buffer || bufferSize < 128) return 0;
	auto* container = (INetworkStringTableContainer*)containerPtr;
	auto* table = container->GetTable(tableIndex);
	if (!table) { snprintf(buffer, bufferSize, "[]"); return 2; }
	int off = snprintf(buffer, bufferSize, "[");
	int numStrings = table->GetNumStrings();
	bool first = true;
	for (int i = 0; i < numStrings && off < bufferSize - 256; i++)
	{
		const char* str = table->GetString(i);
		if (!str) continue;
		if (!first) buffer[off++] = ','; first = false;
		off += snprintf(buffer + off, bufferSize - off, "\"%s\"", str);
	}
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

} // extern "C"
