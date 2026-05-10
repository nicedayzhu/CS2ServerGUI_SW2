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
#include <entity2/entityinstance.h>
#include <entity2/entitysystem.h>
#include <schemasystem/schemasystem.h>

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

// ============ Entity schema field walker (same as original CS2ServerGUI) ============

static void SchemaToString(CSchemaType* pType, CBufferString& buf)
{
	if (!pType) { buf.Insert(0, "?", 1); return; }
	switch (pType->m_eTypeCategory)
	{
	case SCHEMA_TYPE_DECLARED_CLASS: {
		auto* dc = reinterpret_cast<CSchemaType_DeclaredClass*>(pType);
		buf.Insert(0, dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class", -1);
		return;
	}
	case SCHEMA_TYPE_POINTER: {
		auto* ptr = reinterpret_cast<CSchemaType_Ptr*>(pType);
		SchemaToString(ptr->m_pObjectType, buf);
		buf.Insert(buf.Length(), "*", 1);
		return;
	}
	case SCHEMA_TYPE_FIXED_ARRAY: {
		auto* fa = reinterpret_cast<CSchemaType_FixedArray*>(pType);
		SchemaToString(fa->m_pElementType, buf);
		char tmp[32]; int n = snprintf(tmp, 32, "[%d]", fa->m_nElementCount);
		buf.Insert(buf.Length(), tmp, n);
		return;
	}
	case SCHEMA_TYPE_ATOMIC:
		if (pType->m_eAtomicCategory == SCHEMA_ATOMIC_COLLECTION_OF_T) {
			auto* col = reinterpret_cast<CSchemaType_Atomic_CollectionOfT*>(pType);
			SchemaToString(col->m_pTemplateType, buf);
			buf.Insert(buf.Length(), "[]", 2);
			return;
		}
		break;
	}
	char tmp[64];
	pType->ToString(buf, true); // fallback: use virtual ToString
}

static void ReadFieldValue(void* addr, CSchemaType* pType, CBufferString& buf)
{
	if (!addr || !pType) { buf.Insert(0, "null", 4); return; }
	switch (pType->m_eTypeCategory)
	{
	case SCHEMA_TYPE_BUILTIN: {
		uint8 raw[8] = {}; memcpy(raw, addr, 8);
		switch (reinterpret_cast<CSchemaType_Builtin*>(pType)->m_eBuiltinType) {
		case SCHEMA_BUILTIN_TYPE_INT8: { char tmp[16]; snprintf(tmp, 16, "%d", (int)*(int8*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_UINT8: { char tmp[16]; snprintf(tmp, 16, "%u", (unsigned)*(uint8*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_INT16: { char tmp[16]; snprintf(tmp, 16, "%d", (int)*(int16*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_UINT16: { char tmp[16]; snprintf(tmp, 16, "%u", (unsigned)*(uint16*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_INT32: { char tmp[16]; snprintf(tmp, 16, "%d", *(int32*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_UINT32: { char tmp[16]; snprintf(tmp, 16, "%u", *(uint32*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_INT64: { char tmp[24]; snprintf(tmp, 24, "%lld", (long long)*(int64*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_UINT64: { char tmp[24]; snprintf(tmp, 24, "%llu", (unsigned long long)*(uint64*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_FLOAT32: { char tmp[32]; snprintf(tmp, 32, "%.6g", (double)*(float*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_FLOAT64: { char tmp[32]; snprintf(tmp, 32, "%.12g", *(double*)raw); buf.Insert(0, tmp, -1); return; }
		case SCHEMA_BUILTIN_TYPE_BOOL: { buf.Insert(0, *(bool*)raw ? "true" : "false", -1); return; }
		default: break;
		}
		{ char tmp[32]; snprintf(tmp, 32, "0x%llX", (unsigned long long)*(uint64*)raw); buf.Insert(0, tmp, -1); return; }
	}
	case SCHEMA_TYPE_POINTER: {
		void* ptr = *(void**)addr;
		if (!ptr) { buf.Insert(0, "nullptr", 7); return; }
		char tmp[24]; snprintf(tmp, 24, "0x%p", ptr); buf.Insert(0, tmp, -1); return;
	}
	case SCHEMA_TYPE_DECLARED_CLASS: {
		auto* dc = reinterpret_cast<CSchemaType_DeclaredClass*>(pType);
		buf.Insert(0, dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class", -1);
		return;
	}
	case SCHEMA_TYPE_DECLARED_ENUM: {
		char tmp[16]; snprintf(tmp, 16, "%d", *(int32*)addr); buf.Insert(0, tmp, -1); return;
	}
	case SCHEMA_TYPE_ATOMIC:
		if (pType->m_eAtomicCategory == SCHEMA_ATOMIC_COLLECTION_OF_T) {
			auto* col = reinterpret_cast<CSchemaType_Atomic_CollectionOfT*>(pType);
			int count = (int)(intptr_t)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_COUNT, addr, 0, 0);
			char tmp[32]; snprintf(tmp, 32, "[%d]", count); buf.Insert(0, tmp, -1);
			return;
		}
		break;
	case SCHEMA_TYPE_FIXED_ARRAY: {
		auto* fa = reinterpret_cast<CSchemaType_FixedArray*>(pType);
		char tmp[32]; snprintf(tmp, 32, "[%d]", fa->m_nElementCount); buf.Insert(0, tmp, -1);
		return;
	}
	}
	char tmp[24]; snprintf(tmp, 24, "0x%p", addr); buf.Insert(0, tmp, -1);
}

static void DumpEntitySchemaRecurse(void* pEntity, CSchemaClassInfo* pSchema,
	char* buf, int bufSize, int& off, int depth)
{
	if (!pEntity || !pSchema || depth > 3 || off >= bufSize - 512) return;

	for (int i = 0; i < pSchema->m_nFieldCount; i++)
	{
		if (off >= bufSize - 256) break;
		auto& field = pSchema->m_pFields[i];
		void* fieldAddr = (uint8*)pEntity + field.m_nSingleInheritanceOffset;
		auto* pType = field.m_pType;
		if (!pType) continue;

		CBufferStringN<256> typeBuf;
		SchemaToString(pType, typeBuf);

		CBufferStringN<512> valBuf;
		int nestedDepth = -1;
		if (pType->m_eTypeCategory == SCHEMA_TYPE_DECLARED_CLASS)
		{
			ReadFieldValue(fieldAddr, pType, valBuf);
			nestedDepth = depth;
		}
		else if (pType->m_eTypeCategory == SCHEMA_TYPE_POINTER)
		{
			ReadFieldValue(fieldAddr, pType, valBuf);
		}
		else if (pType->m_eTypeCategory == SCHEMA_TYPE_ATOMIC &&
			pType->m_eAtomicCategory == SCHEMA_ATOMIC_COLLECTION_OF_T)
		{
			ReadFieldValue(fieldAddr, pType, valBuf);
			nestedDepth = depth;
		}
		else if (pType->m_eTypeCategory == SCHEMA_TYPE_FIXED_ARRAY)
		{
			ReadFieldValue(fieldAddr, pType, valBuf);
			nestedDepth = depth;
		}
		else
		{
			ReadFieldValue(fieldAddr, pType, valBuf);
		}

		off += snprintf(buf + off, bufSize - off,
			"{\"name\":\"%s\",\"type\":\"%s\",\"offset\":%d,\"value\":\"%s\",\"children\":",
			field.m_pszName, typeBuf.Get(), field.m_nSingleInheritanceOffset, valBuf.Get());

		if (nestedDepth >= 0 && nestedDepth < 3)
		{
			buf[off++] = '[';
			int childrenBefore = off;

			if (pType->m_eTypeCategory == SCHEMA_TYPE_DECLARED_CLASS)
			{
				auto* dc = reinterpret_cast<CSchemaType_DeclaredClass*>(pType);
				if (dc->m_pClassInfo)
					DumpEntitySchemaRecurse(fieldAddr, dc->m_pClassInfo, buf, bufSize, off, nestedDepth + 1);
				for (int b = 0; b < (dc->m_pClassInfo ? dc->m_pClassInfo->m_nBaseClassCount : 0); b++)
				{
					auto& base = dc->m_pClassInfo->m_pBaseClasses[b];
					DumpEntitySchemaRecurse(fieldAddr, base.m_pClass, buf, bufSize, off, nestedDepth + 1);
				}
			}
			else if (pType->m_eTypeCategory == SCHEMA_TYPE_ATOMIC &&
				pType->m_eAtomicCategory == SCHEMA_ATOMIC_COLLECTION_OF_T)
			{
				auto* col = reinterpret_cast<CSchemaType_Atomic_CollectionOfT*>(pType);
				int count = (int)(intptr_t)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_COUNT, fieldAddr, 0, 0);
				for (int ei = 0; ei < count && ei < 50 && off < bufSize - 256; ei++)
				{
					void* elem = (void*)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_ELEMENT_CONST, fieldAddr, ei, 0);
					char eName[16]; snprintf(eName, 16, "[%d]", ei);
					CBufferStringN<256> evBuf;
					ReadFieldValue(elem, col->m_pTemplateType, evBuf);
					off += snprintf(buf + off, bufSize - off,
						"{\"name\":\"%s\",\"type\":\"elem\",\"offset\":%d,\"value\":\"%s\",\"children\":[]},", eName, 0, evBuf.Get());
				}
			}
			else if (pType->m_eTypeCategory == SCHEMA_TYPE_FIXED_ARRAY)
			{
				auto* fa = reinterpret_cast<CSchemaType_FixedArray*>(pType);
				for (int ei = 0; ei < fa->m_nElementCount && ei < 50 && off < bufSize - 256; ei++)
				{
					void* elem = (uint8*)fieldAddr + fa->m_nElementSize * ei;
					char eName[16]; snprintf(eName, 16, "[%d]", ei);
					CBufferStringN<256> evBuf;
					ReadFieldValue(elem, fa->m_pElementType, evBuf);
					off += snprintf(buf + off, bufSize - off,
						"{\"name\":\"%s\",\"type\":\"elem\",\"offset\":%d,\"value\":\"%s\",\"children\":[]},", eName, 0, evBuf.Get());
				}
			}

			if (off == childrenBefore) buf[off++] = ']';
			else { if (buf[off - 1] == ',') off--; buf[off++] = ']'; }
		}
		else
		{
			buf[off++] = '['; buf[off++] = ']';
		}
		buf[off++] = '}'; buf[off++] = ',';
	}

	for (int i = 0; i < pSchema->m_nBaseClassCount; i++)
	{
		auto& base = pSchema->m_pBaseClasses[i];
		DumpEntitySchemaRecurse(pEntity, base.m_pClass, buf, bufSize, off, depth);
	}
}

EXPORT int GetEntitySchemaFields(void* entityPtr, char* buffer, int bufferSize)
{
	if (!entityPtr || !buffer || bufferSize < 256) return 0;
	auto* entity = (CEntityInstance*)entityPtr;
	auto schemaPtr = entity->Schema_DynamicBinding();
	auto* pSchema = schemaPtr.Get();
	if (!pSchema) { int n = snprintf(buffer, bufferSize, "[]"); return n; }

	int off = snprintf(buffer, bufferSize, "[");
	DumpEntitySchemaRecurse(entity, pSchema, buffer, bufferSize, off, 0);
	if (off > 1 && buffer[off - 1] == ',') off--;
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

} // extern "C"
