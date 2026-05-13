/**
 * CS2ServerGUISW2.dll — Native companion DLL for CS2ServerGUI_SW2
 *
 * Provides raw net message hooks, ConVar/Command enumeration & unlock,
 * entity schema field walking, and protobuf debug helpers.
 */

#include <Windows.h>
#include <Psapi.h>
#include <vector>
#include <map>
#include <string>
#include <mutex>
#include <functional>

// Engine SDK
#include <public/engine/igameeventsystem.h>
#include <public/networksystem/inetworkmessages.h>
#include <public/networksystem/inetworkserializer.h>
#include <public/icvar.h>
#include <public/entity2/entitysystem.h>
#include <public/schemasystem/schemasystem.h>
#include <tier1/convar.h>
#include <tier1/bitbuf.h>

// Protobuf
#ifdef GetMessage
#undef GetMessage
#endif
#include <google/protobuf/message.h>
#include "netmessages.pb.h"
#include "usercmd.pb.h"
#include "cs_usercmd.pb.h"
#include "serversideclient.h"

// ── Minimal vtable finder via RTTI (stripped from CModule) ──────────

static void* FindVirtualTable(HMODULE hModule, const std::string& name, int32_t offset = 0)
{
    // Get module info
    MODULEINFO modInfo;
    if (!GetModuleInformation(GetCurrentProcess(), hModule, &modInfo, sizeof(modInfo))) return nullptr;
    uint8_t* base = (uint8_t*)modInfo.lpBaseOfDll;

    // Parse PE sections
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)hModule;
    IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)((uintptr_t)hModule + dos->e_lfanew);
    IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);

    void* dataSec = nullptr;   size_t dataSize = 0;
    void* rdataSec = nullptr;  size_t rdataSize = 0;

    for (int i = 0; i < nt->FileHeader.NumberOfSections; i++)
    {
        const char* secName = (const char*)sec[i].Name;
        void* secPtr = (void*)((uintptr_t)base + sec[i].VirtualAddress);
        size_t secSize = sec[i].Misc.VirtualSize; // Use VirtualSize (in-memory), not SizeOfRawData (on-disk)
        if (strncmp(secName, ".data", 5) == 0) { dataSec = secPtr; dataSize = secSize; }
        if (strncmp(secName, ".rdata", 6) == 0) { rdataSec = secPtr; rdataSize = secSize; }
    }
    if (!dataSec || !rdataSec) return nullptr;

    // Find RTTI type descriptor string ".?AV<name>@@" in .data
    std::string decorated = ".?AV" + name + "@@";
    void* typeDesc = nullptr;
    for (size_t i = 0; i < dataSize - decorated.size(); i++)
    {
        if (memcmp((uint8_t*)dataSec + i, decorated.c_str(), decorated.size() + 1) == 0)
        {
            typeDesc = (void*)((uint8_t*)dataSec + i);
            break;
        }
    }
    if (!typeDesc) return nullptr;

    // typeDesc points to the string; type_info is 0x10 before it
    uint32_t rttiRva = (uint32_t)((uintptr_t)typeDesc - 0x10 - (uintptr_t)base);

    // Find complete object locator pointing to this type descriptor in .rdata
    for (size_t i = 0; i < rdataSize - sizeof(uint32_t); i++)
    {
        if (*(uint32_t*)((uint8_t*)rdataSec + i) != rttiRva) continue;

        // Check COL header (should be 1) and vtable offset
        uintptr_t colHeader = (uintptr_t)((uint8_t*)rdataSec + i) - 0xC;
        if (*(int32_t*)colHeader != 1) continue;  // COL signature must be 1
        if (*(int32_t*)(colHeader + 0x4) != offset) continue;  // vtable offset

        // Find vtable pointing to this COL in .rdata
        for (size_t j = 0; j < rdataSize - sizeof(void*); j++)
        {
            if (*(void**)((uint8_t*)rdataSec + j) == (void*)colHeader)
                return (void*)((uint8_t*)rdataSec + j + 0x8);
        }
    }
    return nullptr;
}

// ── String helpers ──────────────────────────────────────────────────────
static char* CopyStringOut(int* outSize, const std::string& str)
{
    *outSize = (int)str.size();
    size_t bytes = str.size() + 1;
    auto* buf = (char*)CoTaskMemAlloc(bytes);
    if (buf) { memcpy(buf, str.data(), str.size()); buf[str.size()] = 0; }
    return buf;
}

static char* CopyCStringOut(int* outSize, const char* str)
{
    if (!str)
    {
        *outSize = 0;
        return nullptr;
    }

    const size_t len = strlen(str);
    *outSize = (int)len;
    auto* buf = (char*)CoTaskMemAlloc(len + 1);
    if (buf)
    {
        memcpy(buf, str, len);
        buf[len] = 0;
    }
    return buf;
}

static std::string JsonEscape(const std::string& s);

// ── Engine interfaces ──────────────────────────────────────────────────
static HMODULE g_hEngine2 = nullptr;
static INetworkMessages* g_pNetworkMessages = nullptr;
static ICvar* g_pICvar = nullptr;

// g_pSchemaSystem is declared by s2sdk (DECLARE_TIER2_INTERFACE in interfaces.h)
// We reference it directly — it's initialized by the engine before any plugin loads.

// ── VTable hook helpers ─────────────────────────────────────────────────
static bool InstallVTableHook(void** vtable, int index, void* replacement, void*& origOut)
{
    origOut = vtable[index];
    DWORD old;
    VirtualProtect(&vtable[index], sizeof(void*), PAGE_EXECUTE_READWRITE, &old);
    vtable[index] = replacement;
    VirtualProtect(&vtable[index], sizeof(void*), old, &old);
    return true;
}

// ── Callback storage ────────────────────────────────────────────────────
struct ClientCB { uint64_t id; void* fn; };
struct ClientContextCB { uint64_t id; void* fn; };
struct ClientNamedCB { uint64_t id; void* fn; };
struct ServerCB { uint64_t id; void* fn; };
static std::vector<ClientCB> g_ClientCallbacks;
static std::vector<ClientContextCB> g_ClientContextCallbacks;
static std::vector<ClientNamedCB> g_ClientNamedCallbacks;
static std::vector<ServerCB> g_ServerCallbacks;
static std::vector<ServerCB> g_ServerInternalCallbacks;
static uint64_t g_NextCbId = 1;
static std::mutex g_CbLock;

// ── Hook state ──────────────────────────────────────────────────────────
static void* g_FilterOrig = nullptr;
static void* g_SendNetOrig = nullptr;
static void* g_PostEventOrig = nullptr;
static void** g_FilterVTable = nullptr;
static void** g_SendNetVTable = nullptr;
static void** g_PostEventVTable = nullptr;
static int g_FilterIdx = 0;
static int g_SendNetIdx = 15;
static int g_PostEventIdx = 8;
static bool g_PostEventBypass = false;

#ifdef _WIN32
// FindVirtualTable("CServerSideClient", 8) resolves the INetworkMessageProcessingPreFilter
// secondary base on Win64. FilterMessage therefore receives an already-adjusted this-pointer
// that points 8 bytes past the complete CServerSideClient object start.
static constexpr intptr_t kFilterThisAdjust = 8;
#else
// On Linux the same secondary-base RTTI lookup uses -64 for this adjustment.
static constexpr intptr_t kFilterThisAdjust = -64;
#endif

// ── Hook implementations ────────────────────────────────────────────────

typedef bool (*FilterFn)(void*, CNetMessage*, void*);
typedef bool (*SendNetFn)(void*, CNetMessage*, int);
typedef void (*PostEventFn)(void*, int, bool, int, const uint64*, INetworkMessageInternal*, const CNetMessage*, unsigned long, int);

static bool InitInterfaces();
static bool Hook_FilterMessage(void* client, CNetMessage* cMsg, void* netchan);

static uint64_t NormalizeIncomingClientPtr(void* client)
{
    if (!client)
        return 0;

    // Player.GetServerSideClient() exposes the complete CServerSideClient* object address, while
    // FilterMessage runs on the INetworkMessageProcessingPreFilter secondary base. Normalize the
    // hook this-pointer back to the full object address so managed code can compare addresses exactly.
    return (uint64_t)(uintptr_t)((uint8_t*)client - kFilterThisAdjust);
}

static void ReadIncomingClientContext(void* client, int& slotOut, const char*& senderNameOut)
{
    slotOut = 0;
    senderNameOut = nullptr;
    if (!client)
        return;

    // This hook is installed on the INetworkMessageProcessingPreFilterCustom subobject vtable,
    // so the incoming this-pointer is already adjusted like the original CS2ServerGUI SourceHook path.
    auto* filter = (INetworkMessageProcessingPreFilterCustom*)client;
    slotOut = filter->GetPlayerSlot().Get();
    senderNameOut = filter->GetClientName();
}

static bool EnsureClientFilterHookInstalled()
{
    if (g_FilterOrig)
        return true;

    if (!g_hEngine2 && !InitInterfaces())
        return false;

    if (!g_FilterVTable)
    {
        g_FilterVTable = (void**)FindVirtualTable(g_hEngine2, "CServerSideClient", (int32_t)kFilterThisAdjust);
    }

    if (!g_FilterVTable)
        return false;

    return InstallVTableHook(g_FilterVTable, g_FilterIdx, (void*)Hook_FilterMessage, g_FilterOrig);
}

static bool Hook_FilterMessage(void* client, CNetMessage* cMsg, void* netchan)
{
    if (!cMsg) return ((FilterFn)g_FilterOrig)(client, cMsg, netchan);

    auto* info = cMsg->GetNetMessage()->GetNetMessageInfo();
    int msgid = info ? info->m_MessageId : -1;
    int slot = 0;
    const char* senderName = nullptr;
    ReadIncomingClientContext(client, slot, senderName);

    std::lock_guard lock(g_CbLock);
    for (auto& cb : g_ClientCallbacks)
    {
        int r = ((int(*)(int,int,void*))cb.fn)(slot, msgid, cMsg);
        if (r == 1) return true;
        if (r == 2) break;
    }
    for (auto& cb : g_ClientContextCallbacks)
    {
        int r = ((int(*)(uint64_t,int,int,void*,const char*))cb.fn)(NormalizeIncomingClientPtr(client), slot, msgid, cMsg, senderName);
        if (r == 1) return true;
        if (r == 2) break;
    }
    for (auto& cb : g_ClientNamedCallbacks)
    {
        int r = ((int(*)(int,int,void*,const char*))cb.fn)(slot, msgid, cMsg, senderName);
        if (r == 1) return true;
        if (r == 2) break;
    }
    return ((FilterFn)g_FilterOrig)(client, cMsg, netchan);
}

static bool Hook_SendNetMessage(void* client, CNetMessage* cMsg, int bufType)
{
    if (!cMsg) return ((SendNetFn)g_SendNetOrig)(client, cMsg, bufType);

    auto* info = cMsg->GetNetMessage()->GetNetMessageInfo();
    int msgid = info ? info->m_MessageId : -1;

    std::lock_guard lock(g_CbLock);
    for (auto& cb : g_ServerInternalCallbacks)
    {
        int r = ((int(*)(int,int,void*))cb.fn)(0, msgid, cMsg);
        if (r == 1) return true;
        if (r == 2) break;
    }
    return ((SendNetFn)g_SendNetOrig)(client, cMsg, bufType);
}

static void Hook_PostEventAbstract(void* _this, int nSlot, bool bLocal, int nClients,
    const uint64* clients, INetworkMessageInternal* pEvent, const CNetMessage* pData,
    unsigned long nSize, int bufType)
{
    if (!g_PostEventBypass && pEvent && pData)
    {
        int msgid = pEvent->GetNetMessageInfo()->m_MessageId;
        std::lock_guard lock(g_CbLock);
        for (auto& cb : g_ServerCallbacks)
        {
            int r = ((int(*)(uint64_t*,int,void*))cb.fn)(const_cast<uint64_t*>(clients), msgid, (void*)pData);
            if (r == 1) return;
            if (r == 2) break;
        }
    }
    ((PostEventFn)g_PostEventOrig)(_this, nSlot, bLocal, nClients, clients, pEvent, pData, nSize, bufType);
}

// ── Init ────────────────────────────────────────────────────────────────

static bool InitInterfaces()
{
    g_hEngine2 = GetModuleHandleA("engine2.dll");
    if (!g_hEngine2) return false;

    auto CreateIf = (void*(*)(const char*,int*))GetProcAddress(g_hEngine2, "CreateInterface");
    if (!CreateIf) return false;

    g_pNetworkMessages = (INetworkMessages*)CreateIf("NetworkMessagesVersion001", nullptr);

    // ICvar — obtained via SwiftlyS2 and passed from C#, not created here
    // g_pICvar stays null; caller passes icvarPtr directly to enumerate/unlock functions.

    return g_pNetworkMessages != nullptr;
}

// ── Exported API ─────────────────────────────────────────────────────────

extern "C" __declspec(dllexport) bool CS2ServerGUISW2_Startup() { return InitInterfaces(); }

extern "C" __declspec(dllexport) void CS2ServerGUISW2_Shutdown()
{
    std::lock_guard lock(g_CbLock);
    g_ClientCallbacks.clear();
    g_ClientContextCallbacks.clear();
    g_ClientNamedCallbacks.clear();
    g_ServerCallbacks.clear();
    g_ServerInternalCallbacks.clear();

    if (g_FilterVTable && g_FilterOrig) { g_FilterVTable[0] = g_FilterOrig; }
    if (g_SendNetVTable && g_SendNetOrig) { g_SendNetVTable[15] = g_SendNetOrig; }
    if (g_PostEventVTable && g_PostEventOrig) { g_PostEventVTable[8] = g_PostEventOrig; }
}

extern "C" __declspec(dllexport) int CS2ServerGUISW2_GetCNetMessageSize() { return sizeof(CNetMessage); }

extern "C" __declspec(dllexport) char* CS2ServerGUISW2_GetMessageNameById(int* outSize, int msgId)
{
    if (!g_pNetworkMessages) return CopyStringOut(outSize, "");
    auto* netmsg = g_pNetworkMessages->FindNetworkMessageById(msgId);
    if (!netmsg) return CopyStringOut(outSize, "");
    return CopyStringOut(outSize, netmsg->GetUnscopedName());
}

static std::string FormatNetMessageText(const CNetMessage* cmsg)
{
    if (!cmsg)
        return "";

    auto* netmsg = cmsg->GetNetMessage();
    if (netmsg)
    {
        auto* info = netmsg->GetNetMessageInfo();
        if (info && info->m_pBinding)
        {
            CUtlString text;
            const char* result = info->m_pBinding->ToString(cmsg, text);
            if (result && result[0])
                return result;

            const char* buffer = text.String();
            if (buffer && buffer[0])
                return buffer;
        }
    }

    auto* proto = reinterpret_cast<const google::protobuf::MessageLite*>(cmsg->AsProto());
    return proto ? proto->DebugString() : std::string();
}

extern "C" __declspec(dllexport) char* CS2ServerGUISW2_DebugString(int* outSize, void* pCNetMsg)
{
    if (!pCNetMsg) return CopyStringOut(outSize, "");
    return CopyStringOut(outSize, FormatNetMessageText((const CNetMessage*)pCNetMsg));
}

extern "C" __declspec(dllexport) char* CS2ServerGUISW2_FormatMoveDetail(int* outSize, void* pCNetMsg)
{
    if (!pCNetMsg) return CopyStringOut(outSize, "");
    auto* cmsg = (CNetMessage*)pCNetMsg;
    auto* move = cmsg->ToPB<CCLCMsg_Move>();
    if (!move || !move->has_data()) return CopyStringOut(outSize, "no data");

    bf_read buf(move->data().data(), move->data().size());
    // This parser is best-effort for event-log display only. Some move payloads can be truncated
    // or contain layouts we do not fully decode, so prefer a graceful overflow flag over a debug assert.
    buf.SetAssertOnOverflow(false);
    std::string result;

    while (buf.GetNumBytesLeft() > 0)
    {
        auto sz = buf.ReadVarInt32();
        if (sz <= 0 || sz > 262140 || sz > buf.GetNumBytesLeft()) break;
        CSGOUserCmdPB uc;
        if ((buf.GetNumBitsRead() % 8) == 0) {
            if (!uc.ParseFromArray(buf.GetBasePointer() + buf.GetNumBytesRead(), sz)) break;
            buf.SeekRelative(sz * 8);
        } else {
            std::vector<uint8_t> tmp(sz);
            if (!buf.ReadBytes(tmp.data(), sz)) break;
            if (!uc.ParseFromArray(tmp.data(), sz)) break;
        }
        if (!result.empty()) result += "\n";
        result += uc.DebugString();
    }
    return CopyStringOut(outSize, result);
}

// ── Convars / Commands ────────────────────────────────────────────────────

static constexpr uint64_t kUnlockFlagsMask = (1ull << 4) | (1ull << 1) | (1ull << 32);

static void AppendConVarJson(std::string& json, const ConVarData* data)
{
    CBufferStringN<512> defaultValue;
    if (data->HasDefaultValue())
        data->DefaultValueToString(defaultValue);

    json += "{\"name\":\"" + JsonEscape(data->GetName() ? data->GetName() : "") + "\"";
    json += ",\"type\":\"" + JsonEscape(data->GetDataTypeName() ? data->GetDataTypeName() : "") + "\"";
    json += ",\"default\":\"" + JsonEscape(defaultValue.Get()) + "\"";
    json += ",\"flags\":" + std::to_string(data->GetFlags());
    json += ",\"desc\":\"" + JsonEscape(data->GetHelpText() ? data->GetHelpText() : "") + "\"}";
}

static void AppendCommandJson(std::string& json, const ConCommandData* data)
{
    json += "{\"name\":\"" + JsonEscape(data->GetName() ? data->GetName() : "") + "\"";
    json += ",\"flags\":" + std::to_string(data->GetFlags());
    json += ",\"desc\":\"" + JsonEscape(data->GetHelpText() ? data->GetHelpText() : "") + "\"}";
}

static char* EnumerateConVarsImpl(int* outSize, ICvar* icvar)
{
    if (!icvar)
        return CopyStringOut(outSize, "[]");

    std::string json = "[";
    bool first = true;

    for (ConVarRef ref((uint16)0); ref.IsValidRef(); ref = ConVarRef((uint16)(ref.GetAccessIndex() + 1)))
    {
        auto* data = icvar->GetConVarData(ref);
        if (!data)
            break;
        if (!data->GetName() || !data->GetName()[0])
            continue;

        if (!first)
            json += ",";
        first = false;
        AppendConVarJson(json, data);
    }

    json += "]";
    return CopyStringOut(outSize, json);
}

static char* EnumerateCommandsImpl(int* outSize, ICvar* icvar)
{
    if (!icvar)
        return CopyStringOut(outSize, "[]");

    std::string json = "[";
    bool first = true;
    auto* sentinel = icvar->GetConCommandData(ConCommandRef());

    for (ConCommandRef ref((uint16)0); ref.IsValidRef(); ref = ConCommandRef((uint16)(ref.GetAccessIndex() + 1)))
    {
        auto* data = icvar->GetConCommandData(ref);
        if (!data || data == sentinel)
            break;
        if (!data->GetName() || !data->GetName()[0])
            continue;

        if (!first)
            json += ",";
        first = false;
        AppendCommandJson(json, data);
    }

    json += "]";
    return CopyStringOut(outSize, json);
}

static int UnlockConVarsImpl(ICvar* icvar)
{
    if (!icvar)
        return 0;

    int unlocked = 0;
    for (ConVarRef ref((uint16)0); ref.IsValidRef(); ref = ConVarRef((uint16)(ref.GetAccessIndex() + 1)))
    {
        auto* data = icvar->GetConVarData(ref);
        if (!data)
            break;

        auto before = data->GetFlags();
        data->RemoveFlags(kUnlockFlagsMask);
        if (data->GetFlags() != before)
            unlocked++;
    }

    return unlocked;
}

static int UnlockCommandsImpl(ICvar* icvar)
{
    if (!icvar)
        return 0;

    int unlocked = 0;
    auto* sentinel = icvar->GetConCommandData(ConCommandRef());
    for (ConCommandRef ref((uint16)0); ref.IsValidRef(); ref = ConCommandRef((uint16)(ref.GetAccessIndex() + 1)))
    {
        auto* data = icvar->GetConCommandData(ref);
        if (!data || data == sentinel)
            break;

        auto before = data->GetFlags();
        data->RemoveFlags(kUnlockFlagsMask);
        if (data->GetFlags() != before)
            unlocked++;
    }

    return unlocked;
}

extern "C" __declspec(dllexport) char* CS2ServerGUISW2_EnumerateConVars(int* outSize, void* icvarPtr)
{
    __try {
        return EnumerateConVarsImpl(outSize, reinterpret_cast<ICvar*>(icvarPtr));
    }
    __except (EXCEPTION_EXECUTE_HANDLER) {
        return CopyCStringOut(outSize, "[]");
    }
}

extern "C" __declspec(dllexport) char* CS2ServerGUISW2_EnumerateCommands(int* outSize, void* icvarPtr)
{
    __try {
        return EnumerateCommandsImpl(outSize, reinterpret_cast<ICvar*>(icvarPtr));
    }
    __except (EXCEPTION_EXECUTE_HANDLER) {
        return CopyCStringOut(outSize, "[]");
    }
}

extern "C" __declspec(dllexport) int CS2ServerGUISW2_UnlockAllConVars(void* icvarPtr)
{
    __try {
        return UnlockConVarsImpl(reinterpret_cast<ICvar*>(icvarPtr));
    }
    __except (EXCEPTION_EXECUTE_HANDLER) {
        return 0;
    }
}

extern "C" __declspec(dllexport) int CS2ServerGUISW2_UnlockAllCommands(void* icvarPtr)
{
    __try {
        return UnlockCommandsImpl(reinterpret_cast<ICvar*>(icvarPtr));
    }
    __except (EXCEPTION_EXECUTE_HANDLER) {
        return 0;
    }
}

// ── Entity schema walker ────────────────────────────────────────────────

static inline int  PeekI32(const void* p) { int v; memcpy(&v, p, 4); return v; }
static inline unsigned PeekU32(const void* p) { unsigned v; memcpy(&v, p, 4); return v; }
static inline float PeekF32(const void* p) { float v; memcpy(&v, p, 4); return v; }
static inline long long PeekI64(const void* p) { long long v; memcpy(&v, p, 8); return v; }
static inline void* PeekPtr(const void* p) { void* v; memcpy(&v, p, sizeof(v)); return v; }

static std::string JsonEscape(const std::string& s) {
    std::string out;
    for (size_t i = 0; i < s.size(); ) {
        unsigned char c = (unsigned char)s[i];
        if (c == '"' || c == '\\') { out += '\\'; out += (char)c; i++; }
        else if (c < 0x20) { char e[8]; snprintf(e,sizeof(e),"\\u%04x",c); out += e; i++; }
        else if (c >= 0x80) {
            int len = 0; unsigned cp = 0;
            if (c < 0xE0) { len = 2; cp = c & 0x1F; }
            else if (c < 0xF0) { len = 3; cp = c & 0x0F; }
            else if (c < 0xF8) { len = 4; cp = c & 0x07; }
            if (len >= 2 && i + len <= s.size()) {
                bool ok = true;
                for (int j = 1; ok && j < len; j++) {
                    unsigned char nc = (unsigned char)s[i + j];
                    if ((nc >> 6) != 2) ok = false;
                    else cp = (cp << 6) | (nc & 0x3F);
                }
                if (ok) { char e[8]; snprintf(e,sizeof(e),"\\u%04x",cp); out += e; i += len; continue; }
            }
            char e[8]; snprintf(e,sizeof(e),"\\u%04x",c); out += e; i++;
        } else { out += s[i++]; }
    }
    return out;
}

static const char* GetTypeName(CSchemaType* pType) {
    auto cat = pType->m_eTypeCategory;
    if (cat == SCHEMA_TYPE_DECLARED_CLASS) {
        auto* dc = (CSchemaType_DeclaredClass*)pType;
        return dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class";
    }
    if (cat == SCHEMA_TYPE_POINTER) return "ptr";
    if (cat == SCHEMA_TYPE_ATOMIC) {
        if (pType->m_eAtomicCategory == SCHEMA_ATOMIC_COLLECTION_OF_T) return "CUtlVector";
        if (pType->m_eAtomicCategory == SCHEMA_ATOMIC_T) return "CHandle";
        auto* at = (CSchemaType_Atomic*)pType;
        return at->m_pAtomicInfo ? at->m_pAtomicInfo->m_pszName : "atomic";
    }
    if (cat == SCHEMA_TYPE_FIXED_ARRAY) return "fixedarray";
    if (cat == SCHEMA_TYPE_DECLARED_ENUM) return "enum";
    if (cat == SCHEMA_TYPE_BUILTIN) {
        static const char* k[] = { "bool","int8","uint8","int16","uint16","int32","uint32","int64","uint64","float","double" };
        int idx = (int)((CSchemaType_Builtin*)pType)->m_eBuiltinType;
        return (idx >= 0 && idx < 11) ? k[idx] : "builtin";
    }
    return "?";
}

static std::string FormatAtomicValue(void* addr, CSchemaType_Atomic* pType) {
    if (!pType->m_pAtomicInfo) return "?";
    const char* n = pType->m_pAtomicInfo->m_pszName; if (!n) return "?";
    char b[256];
    if (!strcmp(n,"Vector")) { float* v=(float*)addr; snprintf(b,sizeof(b),"%f %f %f",(double)v[0],(double)v[1],(double)v[2]); return b; }
    if (!strcmp(n,"Vector2D")) { float* v=(float*)addr; snprintf(b,sizeof(b),"%f %f",(double)v[0],(double)v[1]); return b; }
    if (!strcmp(n,"Vector4D")) { float* v=(float*)addr; snprintf(b,sizeof(b),"%f %f %f %f",(double)v[0],(double)v[1],(double)v[2],(double)v[3]); return b; }
    if (!strcmp(n,"QAngle")) { float* v=(float*)addr; snprintf(b,sizeof(b),"%f %f %f",(double)v[0],(double)v[1],(double)v[2]); return b; }
    if (!strcmp(n,"Color")) { uint8_t* c=(uint8_t*)addr; snprintf(b,sizeof(b),"%d %d %d %d",c[0],c[1],c[2],c[3]); return b; }
    if (!strcmp(n,"CUtlString")) { const char* s = *(const char**)addr; return s ? "\""+std::string(s)+"\"" : "\"\""; }
    if (!strcmp(n,"CUtlStringToken")) { snprintf(b,sizeof(b),"hash=%u",PeekU32(addr)); return b; }
    if (!strcmp(n,"float32")) { snprintf(b,sizeof(b),"%f",(double)PeekF32(addr)); return b; }
    if (!strcmp(n,"float64")) { double v; memcpy(&v,addr,8); snprintf(b,sizeof(b),"%g",v); return b; }
    if (!strcmp(n,"int32"))  { snprintf(b,sizeof(b),"%d",PeekI32(addr)); return b; }
    if (!strcmp(n,"uint32")) { snprintf(b,sizeof(b),"%u",PeekU32(addr)); return b; }
    if (!strcmp(n,"int64"))  { snprintf(b,sizeof(b),"%lld",PeekI64(addr)); return b; }
    if (!strcmp(n,"uint64")) { unsigned long long v; memcpy(&v,addr,8); snprintf(b,sizeof(b),"%llu",v); return b; }
    if (!strcmp(n,"bool"))   { return PeekI32(addr) ? "true" : "false"; }
    if (!strcmp(n,"CEntityIndex")) { snprintf(b,sizeof(b),"#%d",PeekI32(addr)); return b; }
    if (!strcmp(n,"CEntityHandle") || !strcmp(n,"CHandle")) { unsigned r=PeekU32(addr); snprintf(b,sizeof(b),"#%u (e=%u s=%u)",r,r&0x3FFF,r>>14); return b; }
    if (!strcmp(n,"CNetworkedQuantizedFloat")) { snprintf(b,sizeof(b),"%f",(double)PeekF32(addr)); return b; }
    snprintf(b,sizeof(b),"?(%s)",n); return b;
}

static std::string FormatBuiltinValue(void* addr, CSchemaType_Builtin* bt) {
    char b[64];
    switch (bt->m_eBuiltinType) {
    case SCHEMA_BUILTIN_TYPE_BOOL:    return PeekI32(addr) ? "true" : "false";
    case SCHEMA_BUILTIN_TYPE_CHAR:    case SCHEMA_BUILTIN_TYPE_INT8:  snprintf(b,sizeof(b),"%d",*(int8_t*)addr); break;
    case SCHEMA_BUILTIN_TYPE_UINT8:   snprintf(b,sizeof(b),"%u",*(uint8_t*)addr); break;
    case SCHEMA_BUILTIN_TYPE_INT16:   snprintf(b,sizeof(b),"%d",*(int16_t*)addr); break;
    case SCHEMA_BUILTIN_TYPE_UINT16:  snprintf(b,sizeof(b),"%u",*(uint16_t*)addr); break;
    case SCHEMA_BUILTIN_TYPE_INT32:   snprintf(b,sizeof(b),"%d",PeekI32(addr)); break;
    case SCHEMA_BUILTIN_TYPE_UINT32:  snprintf(b,sizeof(b),"%u",PeekU32(addr)); break;
    case SCHEMA_BUILTIN_TYPE_INT64:   snprintf(b,sizeof(b),"%lld",PeekI64(addr)); break;
    case SCHEMA_BUILTIN_TYPE_UINT64:  { unsigned long long v; memcpy(&v,addr,8); snprintf(b,sizeof(b),"%llu",v); break; }
    case SCHEMA_BUILTIN_TYPE_FLOAT32: snprintf(b,sizeof(b),"%f",(double)PeekF32(addr)); break;
    case SCHEMA_BUILTIN_TYPE_FLOAT64: { double v; memcpy(&v,addr,8); snprintf(b,sizeof(b),"%g",v); break; }
    default: return "?";
    }
    return b;
}

static void FormatFieldValue(void* addr, CSchemaType* pType, bool& isNested, std::string& out) {
    if (!addr) { out = "[null]"; return; }
    auto cat = pType->m_eTypeCategory;
    if (cat == SCHEMA_TYPE_BUILTIN) { out = FormatBuiltinValue(addr, (CSchemaType_Builtin*)pType); return; }
    if (cat == SCHEMA_TYPE_POINTER) { void* p = PeekPtr(addr); char b[32]; snprintf(b,sizeof(b),p?"0x%p":"nullptr",p); out = b; return; }
    if (cat == SCHEMA_TYPE_ATOMIC) {
        auto a = pType->m_eAtomicCategory;
        if (a == SCHEMA_ATOMIC_PLAIN || a == SCHEMA_ATOMIC_T) { out = FormatAtomicValue(addr, (CSchemaType_Atomic*)pType); return; }
    }
    if (cat == SCHEMA_TYPE_DECLARED_CLASS) {
        auto* dc = (CSchemaType_DeclaredClass*)pType;
        out = dc->m_pClassInfo ? dc->m_pClassInfo->m_pszName : "class";
        isNested = true; return;
    }
    if (cat == SCHEMA_TYPE_DECLARED_ENUM) {
        auto* de = (CSchemaType_DeclaredEnum*)pType;
        if (de->m_pEnumInfo)
            for (int i = 0; i < de->m_pEnumInfo->m_nEnumeratorCount; i++)
                if (de->m_pEnumInfo->m_pEnumerators[i].m_nValue == PeekI32(addr))
                    { out = de->m_pEnumInfo->m_pEnumerators[i].m_pszName; return; }
        char b[32]; snprintf(b,sizeof(b),"%d",PeekI32(addr)); out = b; return;
    }
    if (cat == SCHEMA_TYPE_FIXED_ARRAY) {
        auto* fa = (CSchemaType_FixedArray*)pType;
        if (fa->m_pElementType->m_eTypeCategory == SCHEMA_TYPE_BUILTIN &&
            ((CSchemaType_Builtin*)fa->m_pElementType)->m_eBuiltinType == SCHEMA_BUILTIN_TYPE_CHAR)
            { out = "\"" + std::string((char*)addr) + "\""; return; }
        isNested = true; return;
    }
    out = "?";
}

static void WalkSchemaFields(void* entity, CSchemaClassInfo* pSchema, std::string& json, int depth);

static void AppendElement(void* elem, CSchemaType* elemType, int index, int offset, std::string& json, int depth) {
    std::string val; bool nest = false;
    FormatFieldValue(elem, elemType, nest, val);
    json += "{\"name\":\"[" + std::to_string(index) + "]\",\"type\":\"elem\",\"offset\":" + std::to_string(offset) + ",\"value\":\"" + JsonEscape(val) + "\",\"children\":";
    if (nest && depth < 4 && elemType->m_eTypeCategory == SCHEMA_TYPE_DECLARED_CLASS) {
        auto* dc = (CSchemaType_DeclaredClass*)elemType;
        json += "[";
        if (dc->m_pClassInfo) WalkSchemaFields(elem, dc->m_pClassInfo, json, depth + 1);
        if (!json.empty() && json.back() == ',') json.pop_back();
        json += "]";
    } else json += "[]";
    json += "},";
}

static void WalkSchemaFields(void* entity, CSchemaClassInfo* pSchema, std::string& json, int depth) {
    if (!entity || !pSchema || depth > 4) return;
    for (int i = 0; i < pSchema->m_nFieldCount; i++) {
        auto& field = pSchema->m_pFields[i];
        auto* pType = field.m_pType; if (!pType) continue;
        void* fieldPtr = (uint8_t*)entity + field.m_nSingleInheritanceOffset;

        std::string val; bool isNested = false;
        FormatFieldValue(fieldPtr, pType, isNested, val);

        json += "{\"name\":\"" + JsonEscape(field.m_pszName ? field.m_pszName : "") + "\"";
        json += ",\"type\":\"" + JsonEscape(GetTypeName(pType)) + "\"";
        json += ",\"offset\":" + std::to_string(field.m_nSingleInheritanceOffset);
        json += ",\"value\":\"" + JsonEscape(val) + "\"";
        json += ",\"children\":";

        if (isNested && depth < 4) {
            size_t start = json.size(); json += "[";
            auto cat = pType->m_eTypeCategory;
            if (cat == SCHEMA_TYPE_DECLARED_CLASS) {
                auto* dc = (CSchemaType_DeclaredClass*)pType;
                if (dc->m_pClassInfo) {
                    WalkSchemaFields(fieldPtr, dc->m_pClassInfo, json, depth + 1);
                    for (int b = 0; b < dc->m_pClassInfo->m_nBaseClassCount; b++)
                        WalkSchemaFields(fieldPtr, dc->m_pClassInfo->m_pBaseClasses[b].m_pClass, json, depth + 1);
                }
            } else if (cat == SCHEMA_TYPE_ATOMIC && pType->m_eAtomicCategory == SCHEMA_ATOMIC_COLLECTION_OF_T) {
                auto* col = (CSchemaType_Atomic_CollectionOfT*)pType;
                int count = (int)(intptr_t)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_COUNT, fieldPtr, 0, 0);
                for (int ei = 0; ei < count && ei < 50; ei++)
                    AppendElement((void*)col->m_pfnManipulator(SCHEMA_COLLECTION_MANIPULATOR_ACTION_GET_ELEMENT_CONST, fieldPtr, ei, 0), col->m_pTemplateType, ei, 0, json, depth + 1);
            } else if (cat == SCHEMA_TYPE_FIXED_ARRAY) {
                auto* fa = (CSchemaType_FixedArray*)pType;
                for (int ei = 0; ei < fa->m_nElementCount && ei < 50; ei++)
                    AppendElement((uint8_t*)fieldPtr + fa->m_nElementSize * ei, fa->m_pElementType, ei, (int)(fa->m_nElementSize * ei), json, depth + 1);
            }
            if (json.size() == start + 1) json += "]";
            else { if (json.back() == ',') json.pop_back(); json += "]"; }
        } else json += "[]";
        json += "},";
    }
    for (int i = 0; i < pSchema->m_nBaseClassCount; i++)
        WalkSchemaFields(entity, pSchema->m_pBaseClasses[i].m_pClass, json, depth);
}

extern "C" __declspec(dllexport) char* CS2ServerGUISW2_GetEntityFields(int* outSize, void* entityPtr, const char* className) {
    // g_pSchemaSystem is managed by SwiftlyS2 — not accessible from our DLL.
    // Return empty so C# layer falls back to ToSchemaClass reflection.
    return CopyStringOut(outSize, "[]");
}

// ── Callback registration ───────────────────────────────────────────────

extern "C" __declspec(dllexport) uint64_t CS2ServerGUISW2_RegisterClientCallback(void* fn) {
    if (!fn || !EnsureClientFilterHookInstalled()) return 0;
    std::lock_guard lock(g_CbLock); uint64_t id = g_NextCbId++; g_ClientCallbacks.push_back({id, fn}); return id;
}
extern "C" __declspec(dllexport) uint64_t CS2ServerGUISW2_RegisterClientContextCallback(void* fn) {
    if (!fn || !EnsureClientFilterHookInstalled()) return 0;
    std::lock_guard lock(g_CbLock); uint64_t id = g_NextCbId++; g_ClientContextCallbacks.push_back({id, fn}); return id;
}
extern "C" __declspec(dllexport) uint64_t CS2ServerGUISW2_RegisterClientNamedCallback(void* fn) {
    if (!fn || !EnsureClientFilterHookInstalled()) return 0;
    std::lock_guard lock(g_CbLock); uint64_t id = g_NextCbId++; g_ClientNamedCallbacks.push_back({id, fn}); return id;
}
extern "C" __declspec(dllexport) uint64_t CS2ServerGUISW2_RegisterServerCallback(void* fn) {
    std::lock_guard lock(g_CbLock); uint64_t id = g_NextCbId++; g_ServerCallbacks.push_back({id, fn}); return id;
}
extern "C" __declspec(dllexport) uint64_t CS2ServerGUISW2_RegisterServerInternalCallback(void* fn) {
    std::lock_guard lock(g_CbLock); uint64_t id = g_NextCbId++; g_ServerInternalCallbacks.push_back({id, fn}); return id;
}
extern "C" __declspec(dllexport) void CS2ServerGUISW2_UnregisterCallback(uint64_t id) {
    std::lock_guard lock(g_CbLock);
    auto pred = [id](auto& c) { return c.id == id; };
    std::erase_if(g_ClientCallbacks, pred);
    std::erase_if(g_ClientContextCallbacks, pred);
    std::erase_if(g_ClientNamedCallbacks, pred);
    std::erase_if(g_ServerCallbacks, pred);
    std::erase_if(g_ServerInternalCallbacks, pred);
}

// ── DLL entry ───────────────────────────────────────────────────────────
BOOL WINAPI DllMain(HINSTANCE hDll, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(hDll);
    return TRUE;
}
