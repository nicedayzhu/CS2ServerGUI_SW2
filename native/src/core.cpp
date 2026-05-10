/**
 * CS2ServerGUI Native Companion DLL
 * Provides: vtable hooks, ICvar enumeration, string table enumeration
 * Zero SDK dependency - all pointers from C#
 */
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#include <cstdint>
#include <cstdio>

// ===== VTable helper (must be outside extern "C") =====
template<typename Fn>
Fn VCall(void* obj, int index) { return (Fn)(*(void***)obj)[index]; }

// ===== Constants =====
#define FCVAR_HIDDEN             (1ULL << 4)
#define FCVAR_DEVELOPMENT_ONLY   (1ULL << 1)
#define ICVAR_VT_FINDCONCOMMAND  17

extern "C" {

// ===== Callback types =====
typedef void (*NetMsgCallback)(int direction, int msgId, const char* name, const char* data, int playerId, const char* senderName);

// ===== Minimal ConCommandBase layout =====
struct ConCmdBase { void* vtable; uint8_t pad[48]; uint64_t flags; };

// ===== Net message hooks =====
struct VTableHook { void* entry; void* original; };
static VTableHook g_filterHook, g_sendHook;
static NetMsgCallback g_callback = nullptr;
static bool g_hooksInstalled = false;

static bool Hook_FilterMessage(void* pThis, void* pMsg, void* pNetChan)
{
	int msgId = *(int*)((uint8_t*)pMsg + 16);
	int msgSize = *(int*)((uint8_t*)pMsg + 20); // approximate size field
	char buf[64] = {};
	snprintf(buf, sizeof(buf), "[size=%d]", msgSize > 0 ? msgSize : 0);
	char senderBuf[128] = {};
	void* clientNamePtr = *(void**)((uint8_t*)pNetChan + 64);
	if (clientNamePtr) strncpy(senderBuf, (const char*)clientNamePtr, 127);
	if (g_callback) g_callback(0, msgId, "", buf, 0, senderBuf);
	auto orig = (bool(*)(void*,void*,void*))g_filterHook.original;
	return orig ? orig(pThis, pMsg, pNetChan) : true;
}

static bool Hook_SendNetMessage(void* pThis, void* pMsg, int bufType)
{
	int msgId = *(int*)((uint8_t*)pMsg + 16);
	int msgSize = *(int*)((uint8_t*)pMsg + 20);
	char buf[64] = {};
	snprintf(buf, sizeof(buf), "[size=%d]", msgSize > 0 ? msgSize : 0);
	if (g_callback) g_callback(1, msgId, "", buf, 0, "");
	auto orig = (bool(*)(void*,void*,int))g_sendHook.original;
	return orig ? orig(pThis, pMsg, bufType) : true;
}

static bool Hook_SendNetMessage(void* pThis, void* pMsg, int bufType)
{
	int msgId = *(int*)((uint8_t*)pMsg + 16);
	if (g_callback) g_callback(1, msgId, "", "", 0, "");
	auto orig = (bool(*)(void*,void*,int))g_sendHook.original;
	return orig ? orig(pThis, pMsg, bufType) : true;
}

__declspec(dllexport) int InstallNetHooks(void* filterVTable, void* sendNetVTable, NetMsgCallback callback)
{
	if (g_hooksInstalled) return 0;
	g_callback = callback;
	if (filterVTable) {
		g_filterHook.entry = (void**)((uint8_t*)filterVTable + 0);
		g_filterHook.original = *(void**)g_filterHook.entry;
		DWORD old; VirtualProtect(g_filterHook.entry, 8, PAGE_READWRITE, &old);
		*(void**)g_filterHook.entry = (void*)Hook_FilterMessage;
		VirtualProtect(g_filterHook.entry, 8, old, &old);
	}
	if (sendNetVTable) {
		g_sendHook.entry = (void**)((uint8_t*)sendNetVTable + 15 * 8);
		g_sendHook.original = *(void**)g_sendHook.entry;
		DWORD old; VirtualProtect(g_sendHook.entry, 8, PAGE_READWRITE, &old);
		*(void**)g_sendHook.entry = (void*)Hook_SendNetMessage;
		VirtualProtect(g_sendHook.entry, 8, old, &old);
	}
	g_hooksInstalled = true; return 1;
}

__declspec(dllexport) void RemoveNetHooks()
{
	if (!g_hooksInstalled) return;
	VTableHook* hooks[] = {&g_filterHook, &g_sendHook};
	for (int i = 0; i < 2; i++) {
		auto* h = hooks[i];
		if (h->original) { DWORD o; VirtualProtect(h->entry, 8, PAGE_READWRITE, &o); *(void**)h->entry = h->original; VirtualProtect(h->entry, 8, o, &o); }
	}
	g_hooksInstalled = false; g_callback = nullptr;
}

// ===== ConVar enumeration =====
__declspec(dllexport) int EnumerateConVars(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr || !buffer || bufferSize < 32) return 0;
	auto findBase = VCall<void*(*)(void*,const char*)>(icvarPtr, ICVAR_VT_FINDCONCOMMAND);
	
	static const char* names[] = {
		"sv_cheats","sv_accelerate","sv_airaccelerate","sv_gravity","sv_friction","sv_maxspeed",
		"sv_stopspeed","sv_maxvelocity","sv_jump_impulse","mp_timelimit","mp_roundtime",
		"mp_startmoney","mp_maxmoney","mp_freezetime","mp_buytime","mp_c4timer","mp_halftime",
		"mp_autokick","mp_autoteambalance","mp_friendlyfire","hostname","rcon_password",
		"sv_password","sv_region","sv_tags","tv_enable","bot_quota","bot_difficulty",
		"sv_alltalk","sv_deadtalk","sv_voiceenable","sv_lan","sv_allow_votes",
		"sv_infinite_ammo","sv_regeneration_force_on","sv_showimpacts","sv_showimpacts_time",
		nullptr
	};
	
	int off = snprintf(buffer, bufferSize, "[");
	for (int i = 0; names[i]; i++) {
		auto* cmd = (ConCmdBase*)findBase(icvarPtr, names[i]);
		if (!cmd) continue;
		const char* name = *(const char**)((uint8_t*)cmd + 8);
		const char* desc = *(const char**)((uint8_t*)cmd + 32);
		const char* defVal = *(const char**)((uint8_t*)cmd + 72);
		bool isConVar = defVal && strlen(defVal) < 200;
		if (off > 1) buffer[off++] = ',';
		off += snprintf(buffer + off, bufferSize - off,
			"{\"name\":\"%s\",\"type\":\"%s\",\"default\":\"%s\",\"flags\":%llu,\"desc\":\"%s\"}",
			name ? name : "?", isConVar ? "convar" : "cmd", defVal ? defVal : "",
			cmd->flags, desc ? desc : "");
		if (off >= bufferSize - 256) break;
	}
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

__declspec(dllexport) int EnumerateCommands(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr || !buffer || bufferSize < 32) return 0;
	auto findBase = VCall<void*(*)(void*,const char*)>(icvarPtr, ICVAR_VT_FINDCONCOMMAND);
	
	static const char* cmds[] = {"sv_cheats","mp_restartgame","mp_warmup_start","mp_warmup_end",
		"changelevel","map","kick","kickid","status","ping","bot_add","bot_kick",
		"say","say_team","exec","echo","find","help","cvarlist",
		"ent_create","ent_remove","ent_fire","give","noclip","god","kill",nullptr};
	
	int off = snprintf(buffer, bufferSize, "[");
	for (int i = 0; cmds[i]; i++) {
		auto* cmd = (ConCmdBase*)findBase(icvarPtr, cmds[i]);
		if (!cmd) continue;
		const char* name = *(const char**)((uint8_t*)cmd + 8);
		const char* desc = *(const char**)((uint8_t*)cmd + 32);
		if (off > 1) buffer[off++] = ',';
		off += snprintf(buffer + off, bufferSize - off,
			"{\"name\":\"%s\",\"flags\":%llu,\"desc\":\"%s\"}",
			name?name:"?", cmd->flags, desc?desc:"");
		if (off >= bufferSize - 256) break;
	}
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

__declspec(dllexport) int UnlockAll(void* icvarPtr)
{
	if (!icvarPtr) return 0;
	auto findBase = VCall<void*(*)(void*,const char*)>(icvarPtr, ICVAR_VT_FINDCONCOMMAND);
	static const char* names[] = {"sv_cheats","sv_showimpacts","sv_showimpacts_time",
		"sv_alltalk","mp_freezetime","mp_timelimit","mp_maxmoney","sv_infinite_ammo",nullptr};
	int u = 0;
	for (int i = 0; names[i]; i++) {
		auto* cmd = (ConCmdBase*)findBase(icvarPtr, names[i]);
		if (cmd) { cmd->flags &= ~(FCVAR_HIDDEN | FCVAR_DEVELOPMENT_ONLY); u++; }
	}
	return u;
}

// ===== String table enumeration =====
__declspec(dllexport) int EnumerateStringTables(void* containerPtr, char* buffer, int bufferSize)
{
	if (!containerPtr || !buffer || bufferSize < 32) return 0;
	auto findById = VCall<void*(*)(void*,int)>(containerPtr, 6); // GetTableById vtable index 6
	auto getNumTables = VCall<int(*)(void*)>(containerPtr, 4);  // GetNumTables vtable index 4 (approx)
	
	int maxTables = 64; // safety limit
	int off = snprintf(buffer, bufferSize, "[");
	bool first = true;

	// Try by ID enumeration (IDs are usually contiguous from 0)
	for (int id = 0; id < maxTables; id++)
	{
		void* table = findById(containerPtr, id);
		if (!table) continue;
		
		int num = *(int*)((uint8_t*)table + 16);
		const char* name = *(const char**)((uint8_t*)table + 0); // vtable+0 then name at offset
		// Read table name from the object (offset varies, try common offsets)
		if (!name) name = *(const char**)((uint8_t*)table + 32);
		if (!name) name = "?";
		
		if (!first) { buffer[off++] = ','; }
		first = false;
		off += snprintf(buffer + off, bufferSize - off,
			"{\"id\":%d,\"name\":\"%s\",\"numStrings\":%d}", id, name, num);
		if (off >= bufferSize - 256) break;
	}
	off += snprintf(buffer + off, bufferSize - off, "]");
	return off;
}

} // extern "C"