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
#include <cstdarg>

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

// ============ Entity schema field walker (adapted from original CS2ServerGUI) ============

#include <entity2/entitysystem.h>
#include <schemasystem/schemasystem.h>

// Simple string buffer for formatting (avoids CUtlString/CBufferString linking issues)
struct StrBuf { char* buf; int cap; int len; void append(const char* s, int n) { int c = n; if (len + c >= cap) c = cap - len - 1; if (c > 0) { memcpy(buf + len, s, c); len += c; buf[len] = 0; } } };

static void BufAppendF(StrBuf& b, const char* fmt, ...) {
	va_list args; va_start(args, fmt);
	int n = vsnprintf(b.buf + b.len, b.cap - b.len, fmt, args);
	va_end(args);
	if (n > 0) { b.len += (n < b.cap - b.len ? n : b.cap - b.len - 1); b.buf[b.len] = 0; }
}

static void WriteJsonEscaped(StrBuf& w, const char* s) {
	if (!s) { w.append("null", 4); return; }
	while (*s) { if (*s == '"' || *s == '\\') w.append("\\", 1); w.append(s, 1); s++; }
}

static const char* DumpBuiltinValue(void* value, CSchemaType_Builtin* pType, char* tmp, int tmpSize) {
	switch (pType->m_eBuiltinType) {
	case SCHEMA_BUILTIN_TYPE_BOOL:   snprintf(tmp, tmpSize, "%s", *(bool*)value ? "true" : "false"); break;
	case SCHEMA_BUILTIN_TYPE_CHAR:   snprintf(tmp, tmpSize, "%d", (int)*(char*)value); break;
	case SCHEMA_BUILTIN_TYPE_INT8:   snprintf(tmp, tmpSize, "%d", (int)*(int8*)value); break;
	case SCHEMA_BUILTIN_TYPE_UINT8:  snprintf(tmp, tmpSize, "%u", (unsigned)*(uint8*)value); break;
	case SCHEMA_BUILTIN_TYPE_INT16:  snprintf(tmp, tmpSize, "%d", (int)*(int16*)value); break;
	case SCHEMA_BUILTIN_TYPE_UINT16: snprintf(tmp, tmpSize, "%u", (unsigned)*(uint16*)value); break;
	case SCHEMA_BUILTIN_TYPE_INT32:  snprintf(tmp, tmpSize, "%d", *(int32*)value); break;
	case SCHEMA_BUILTIN_TYPE_UINT32: snprintf(tmp, tmpSize, "%u", *(uint32*)value); break;
	case SCHEMA_BUILTIN_TYPE_INT64:  snprintf(tmp, tmpSize, "%lld", (long long)*(int64*)value); break;
	case SCHEMA_BUILTIN_TYPE_UINT64: snprintf(tmp, tmpSize, "%llu", (unsigned long long)*(uint64*)value); break;
	case SCHEMA_BUILTIN_TYPE_FLOAT32: snprintf(tmp, tmpSize, "%f", (double)*(float*)value); break;
	case SCHEMA_BUILTIN_TYPE_FLOAT64: snprintf(tmp, tmpSize, "%g", *(double*)value); break;
	default: snprintf(tmp, tmpSize, "?(Builtin)"); break;
	}
	return tmp;
}

static const char* FormatAtomicBasicValue(void* value, CSchemaType_Atomic* pType, char* tmp, int tmpSize) {
	if (!pType->m_pAtomicInfo) return "?(Atomic)";
	const char* name = pType->m_pAtomicInfo->m_pszName;
	if (!strcmp(name, "Vector")) { auto& v = *(Vector*)value; snprintf(tmp, tmpSize, "%f %f %f", v.x, v.y, v.z); return tmp; }
	if (!strcmp(name, "Vector2D")) { auto& v = *(Vector2D*)value; snprintf(tmp, tmpSize, "%f %f", v.x, v.y); return tmp; }
	if (!strcmp(name, "Vector4D")) { auto& v = *(Vector4D*)value; snprintf(tmp, tmpSize, "%f %f %f %f", v.x, v.y, v.z, v.w); return tmp; }
	if (!strcmp(name, "QAngle")) { auto& v = *(QAngle*)value; snprintf(tmp, tmpSize, "%f %f %f", v.x, v.y, v.z); return tmp; }
	if (!strcmp(name, "Color")) { auto& c = *(Color*)value; snprintf(tmp, tmpSize, "%d %d %d %d", c.r(), c.g(), c.b(), c.a()); return tmp; }
	if (!strcmp(name, "CUtlSymbolLarge")) { snprintf(tmp, tmpSize, "\"%s\"", ((CUtlSymbolLarge*)value)->String()); return tmp; }
	if (!strcmp(name, "CUtlString")) { snprintf(tmp, tmpSize, "\"%s\"", ((CUtlString*)value)->Get()); return tmp; }
	if (!strcmp(name, "CNetworkedQuantizedFloat")) { snprintf(tmp, tmpSize, "%f", *(float*)value); return tmp; }
	if (!strcmp(name, "CUtlStringToken")) { snprintf(tmp, tmpSize, "%u", ((CUtlStringToken*)value)->GetHashCode()); return tmp; }
	if (!strcmp(name, "CUtlStringSymbolLarge")) { snprintf(tmp, tmpSize, "\"%s\"", ((CUtlSymbolLarge*)value)->String()); return tmp; }
	return "?(Atomic)";
}

static const char* FormatAtomicTValue(void* value, CSchemaType_Atomic_T* pType, char* tmp, int tmpSize) {
	if (!pType->m_pAtomicInfo) return "?(AtomicT)";
	if (!strcmp(pType->m_pAtomicInfo->m_pszName, "CHandle")) {
		auto& handle = *(CEntityHandle*)value;
		snprintf(tmp, tmpSize, "CHandle[#%d]", handle.GetEntryIndex());
		return tmp;
	}
	return "?(AtomicT)";
}

static void FormatStringValue(void* ptr, CSchemaType* pType, bool* isNested, const char* fieldName, char* out, int outSize) {
	if (!ptr) { snprintf(out, outSize, "[null]"); return; }
	if (pType->m_eTypeCategory == SCHEMA_TYPE_BUILTIN) {
		snprintf(out, outSize, "%s", DumpBuiltinValue(ptr, (CSchemaType_Builtin*)pType, out, outSize));
		return;
	}
	if (pType->m_eTypeCategory == SCHEMA_TYPE_POINTER) {
		void* deref = *(void**)ptr;
		snprintf(out, outSize, deref ? "0x%p" : "nullptr", deref);
		return;
	}
	if (pType->m_eTypeCategory == SCHEMA_TYPE_FIXED_ARRAY) {
		auto* fa = (CSchemaType_FixedArray*)pType;
		if (fa->m_pElementType->m_eTypeCategory == SCHEMA_TYPE_BUILTIN &&
			((CSchemaType_Builtin*)fa->m_pElementType)->m_eBuiltinType == SCHEMA_BUILTIN_TYPE_CHAR) {
			snprintf(out, outSize, "\"%s\"", (char*)ptr);
			return;
		}
		*isNested = true;
		return;
	}
	if (pType->m_eTypeCategory == SCHEMA_TYPE_ATOMIC) {
		if (pType->m_eAtomicCategory == SCHEMA_ATOMIC_PLAIN) {
			snprintf(out, outSize, "%s", FormatAtomicBasicValue(ptr, (CSchemaType_Atomic*)pType, out, outSize));
			return;
		}
		if (pType->m_eAtomicCategory == SCHEMA_ATOMIC_T) {
			snprintf(out, outSize, "%s", FormatAtomicTValue(ptr, (CSchemaType_Atomic_T*)pType, out, outSize));
			return;
		}
	}
	if (pType->m_eTypeCategory == SCHEMA_TYPE_DECLARED_CLASS) {
		auto* dc = (CSchemaType_DeclaredClass*)pType;
		snprintf(out, outSize, "%s", dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class");
		*isNested = true;
		return;
	}
	if (pType->m_eTypeCategory == SCHEMA_TYPE_DECLARED_ENUM) {
		auto* de = (CSchemaType_DeclaredEnum*)pType;
		if (de->m_pEnumInfo) {
			auto* ei = de->m_pEnumInfo;
			for (int i = 0; i < ei->m_nEnumeratorCount; i++) {
				auto& en = ei->m_pEnumerators[i];
				int64 val = ei->m_nSize == 8 ? *(int64*)ptr : ei->m_nSize == 4 ? *(int32*)ptr : ei->m_nSize == 2 ? *(int16*)ptr : *(int8*)ptr;
				if (en.m_nValue == val) { snprintf(out, outSize, "%s", en.m_pszName); return; }
			}
		}
		snprintf(out, outSize, "?(Enum)");
		return;
	}
}

// Builds JSON for schema fields recursively (depth-limited)
static void DumpSchemaRecurse(void* pEntity, CSchemaClassInfo* pSchema, StrBuf& out, int depth) {
	if (!pEntity || !pSchema || depth > 4 || out.len >= out.cap - 512) return;

	for (int i = 0; i < pSchema->m_nFieldCount; i++) {
		if (out.len >= out.cap - 256) break;
		auto& field = pSchema->m_pFields[i];
		void* fieldPtr = (uint8*)pEntity + field.m_nSingleInheritanceOffset;
		auto* pType = field.m_pType;
		if (!pType) continue;

		// Get type name: use the type traits or UseToString on pType
		const char* typeName = "?";
		auto eCat = pType->m_eTypeCategory;
		auto eAtom = pType->m_eAtomicCategory;
		if (eCat == SCHEMA_TYPE_DECLARED_CLASS) {
			auto* dc = (CSchemaType_DeclaredClass*)pType;
			typeName = dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class";
		} else if (eCat == SCHEMA_TYPE_POINTER) {
			auto* pt = (CSchemaType_Ptr*)pType;
			typeName = "ptr";
		} else if (eCat == SCHEMA_TYPE_ATOMIC) {
			if (eAtom == SCHEMA_ATOMIC_COLLECTION_OF_T) typeName = "CUtlVector";
			else if (eAtom == SCHEMA_ATOMIC_T) typeName = "CHandle";
			else {
				auto* at = (CSchemaType_Atomic*)pType;
				typeName = at->m_pAtomicInfo ? at->m_pAtomicInfo->m_pszName : "atomic";
			}
		} else if (eCat == SCHEMA_TYPE_FIXED_ARRAY) typeName = "fixedarray";
		else if (eCat == SCHEMA_TYPE_BUILTIN) {
			auto* bt = (CSchemaType_Builtin*)pType;
			switch (bt->m_eBuiltinType) {
				case SCHEMA_BUILTIN_TYPE_BOOL: typeName = "bool"; break;
				case SCHEMA_BUILTIN_TYPE_CHAR: typeName = "char"; break;
				case SCHEMA_BUILTIN_TYPE_INT8: typeName = "int8"; break;
				case SCHEMA_BUILTIN_TYPE_UINT8: typeName = "uint8"; break;
				case SCHEMA_BUILTIN_TYPE_INT16: typeName = "int16"; break;
				case SCHEMA_BUILTIN_TYPE_UINT16: typeName = "uint16"; break;
				case SCHEMA_BUILTIN_TYPE_INT32: typeName = "int32"; break;
				case SCHEMA_BUILTIN_TYPE_UINT32: typeName = "uint32"; break;
				case SCHEMA_BUILTIN_TYPE_INT64: typeName = "int64"; break;
				case SCHEMA_BUILTIN_TYPE_UINT64: typeName = "uint64"; break;
				case SCHEMA_BUILTIN_TYPE_FLOAT32: typeName = "float"; break;
				case SCHEMA_BUILTIN_TYPE_FLOAT64: typeName = "double"; break;
				default: typeName = "builtin"; break;
			}
		} else if (eCat == SCHEMA_TYPE_DECLARED_ENUM) typeName = "enum";

		char valueStr[256] = {};
		bool isNested = false;
		FormatStringValue(fieldPtr, pType, &isNested, field.m_pszName, valueStr, sizeof(valueStr));

		BufAppendF(out, "{\"name\":\"%s\",\"type\":\"%s\",\"offset\":%d,\"value\":\"", field.m_pszName, typeName, field.m_nSingleInheritanceOffset);
		WriteJsonEscaped(out, valueStr);
		out.append("\",\"children\":", 12);

		if (isNested && depth < 4) {
			out.append("[", 1);
			int kidsBefore = out.len;

			if (eCat == SCHEMA_TYPE_DECLARED_CLASS) {
				auto* dc = (CSchemaType_DeclaredClass*)pType;
				if (dc->m_pClassInfo) {
					DumpSchemaRecurse(fieldPtr, dc->m_pClassInfo, out, depth + 1);
					for (int b = 0; b < dc->m_pClassInfo->m_nBaseClassCount; b++)
						DumpSchemaRecurse(fieldPtr, dc->m_pClassInfo->m_pBaseClasses[b].m_pClass, out, depth + 1);
				}
			} else if (eCat == SCHEMA_TYPE_ATOMIC && eAtom == SCHEMA_ATOMIC_COLLECTION_OF_T) {
				auto* col = (CSchemaType_Atomic_CollectionOfT*)pType;
				int count = (int)(intptr_t)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_COUNT, fieldPtr, 0, 0);
				for (int ei = 0; ei < count && ei < 50 && out.len < out.cap - 256; ei++) {
					void* elem = (void*)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_ELEMENT_CONST, fieldPtr, ei, 0);
					char ev[256] = {}, en[16]; snprintf(en, 16, "[%d]", ei);
					bool nest = false;
					FormatStringValue(elem, col->m_pTemplateType, &nest, en, ev, sizeof(ev));
					BufAppendF(out, "{\"name\":\"%s\",\"type\":\"elem\",\"offset\":0,\"value\":\"", en);
					WriteJsonEscaped(out, ev);
					out.append("\",\"children\":[]},", 17);
				}
			} else if (eCat == SCHEMA_TYPE_FIXED_ARRAY) {
				auto* fa = (CSchemaType_FixedArray*)pType;
				for (int ei = 0; ei < fa->m_nElementCount && ei < 50 && out.len < out.cap - 256; ei++) {
					void* elem = (uint8*)fieldPtr + fa->m_nElementSize * ei;
					char ev[256] = {}, en[16]; snprintf(en, 16, "[%d]", ei);
					bool nest = false;
					FormatStringValue(elem, fa->m_pElementType, &nest, en, ev, sizeof(ev));
					BufAppendF(out, "{\"name\":\"%s\",\"type\":\"elem\",\"offset\":%d,\"value\":\"", en, (int)(fa->m_nElementSize * ei));
					WriteJsonEscaped(out, ev);
					out.append("\",\"children\":[]},", 17);
				}
			}

			if (out.len == kidsBefore) out.append("]", 1);
			else { if (out.buf[out.len - 1] == ',') out.len--; out.append("]", 1); }
		} else {
			out.append("[]", 2);
		}
		out.append("},", 2);
	}

	// Base classes
	for (int i = 0; i < pSchema->m_nBaseClassCount; i++) {
		DumpSchemaRecurse(pEntity, pSchema->m_pBaseClasses[i].m_pClass, out, depth);
	}
}

EXPORT int GetEntitySchemaFields(void* entityPtr, char* buffer, int bufferSize)
{
	if (!entityPtr || !buffer || bufferSize < 256) return 0;
	auto* entity = (CEntityInstance*)entityPtr;
	auto schemaPtr = entity->Schema_DynamicBinding();
	auto* pSchema = schemaPtr.Get();
	if (!pSchema) { int n = snprintf(buffer, bufferSize, "[]"); return n; }

	StrBuf sb = { buffer, bufferSize, 0 };
	sb.append("[", 1);
	DumpSchemaRecurse(entity, pSchema, sb, 0);
	if (sb.len > 1 && sb.buf[sb.len - 1] == ',') sb.len--;
	sb.append("]", 1);
	return sb.len;
}

} // extern "C"
