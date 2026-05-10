/**
 * CS2ServerGUI Native Companion DLL
 * Cross-platform: Windows + Linux
 */
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#define EXPORT __declspec(dllexport)
#define VPROT_READWRITE PAGE_READWRITE
#define vprotect(addr, size, prot) VirtualProtect(addr, size, prot, &old); DWORD old
#else
#include <unistd.h>
#include <sys/mman.h>
#define EXPORT __attribute__((visibility("default")))
#define VPROT_READWRITE (PROT_READ | PROT_WRITE)
inline void vprotect(void* addr, size_t size, int prot) {
    uintptr_t page = (uintptr_t)addr & ~((uintptr_t)sysconf(_SC_PAGESIZE)-1);
    mprotect((void*)page, size + ((uintptr_t)addr - page), prot);
}
#endif

#include <cstdint>
#include <cstdio>
#include <cstring>

// s2sdk headers for net message access
#include <networksystem/inetworkmessages.h>
#include <tier1/utlstring.h>
#include <tier1/convar.h>
#include <tier1/bitbuf.h>

// Protobuf headers for clc_Move parsing
#include "netmessages.pb.h"
#include "usercmd.pb.h"
#include "cs_usercmd.pb.h"

template<typename Fn> Fn VCall(void* obj, int index) { return (Fn)(*(void***)obj)[index]; }

#ifndef FCVAR_DEVELOPMENT_ONLY
#define FCVAR_DEVELOPMENT_ONLY (1ULL << 1)
#endif

extern "C" {

typedef void (*NetMsgCallback)(int direction, int msgId, const char* name, const char* data, int playerId, const char* senderName);

struct ConCmdBase { void* vtable; uint8_t pad[48]; uint64_t flags; };
struct VTableHook { void* entry; void* original; };
static VTableHook g_filterHook, g_sendHook;
static NetMsgCallback g_callback = nullptr;
static bool g_installed = false;

static bool Hook_FilterMessage(void* pThis, void* pMsg, void* pNetChan)
{
	auto* pData = (CNetMessage*)pMsg;
	int msgId = pData->GetNetMessage()->GetNetMessageInfo()->m_MessageId;
	char nameBuf[128] = {}, dataBuf[4096] = {};
	strncpy(nameBuf, pData->GetNetMessage()->GetNetMessageInfo()->m_pBinding->GetName(), 127);

	if (msgId == 17) // CLC_Messages::clc_Move
	{
		auto* msg = pData->ToPB<CCLCMsg_Move>();
		if (msg && msg->has_data())
		{
			CSGOUserCmdPB userCmd;
			userCmd.ParseFromArray(msg->data().data(), msg->data().size());
			strncpy(dataBuf, userCmd.DebugString().c_str(), 4095);
		}
	}
	else
	{
		CUtlString str;
		pData->GetNetMessage()->GetNetMessageInfo()->m_pBinding->ToString(pData, str);
		strncpy(dataBuf, str.String(), 4095);
	}

	char senderBuf[128] = {};
	void* clientNamePtr = *(void**)((uint8_t*)pNetChan + 64);
	if (clientNamePtr) strncpy(senderBuf, (const char*)clientNamePtr, 127);
	if (g_callback) g_callback(0, msgId, nameBuf, dataBuf, 0, senderBuf);
	auto orig = (bool(*)(void*,void*,void*))g_filterHook.original;
	return orig ? orig(pThis, pMsg, pNetChan) : true;
}

static bool Hook_SendNetMessage(void* pThis, void* pMsg, int bufType)
{
	auto* pData = (CNetMessage*)pMsg;
	int msgId = pData->GetNetMessage()->GetNetMessageInfo()->m_MessageId;
	char nameBuf[128] = {}, dataBuf[4096] = {};
	strncpy(nameBuf, pData->GetNetMessage()->GetNetMessageInfo()->m_pBinding->GetName(), 127);
	CUtlString str;
	pData->GetNetMessage()->GetNetMessageInfo()->m_pBinding->ToString(pData, str);
	strncpy(dataBuf, str.String(), 4095);
	if (g_callback) g_callback(1, msgId, nameBuf, dataBuf, 0, "");
	auto orig = (bool(*)(void*,void*,int))g_sendHook.original;
	return orig ? orig(pThis, pMsg, bufType) : true;
}

static void patchVTable(void** entry, void* hook)
{
	void* orig = *(void**)entry;
	g_filterHook.original = orig; // reuse field for temporary original
	vprotect(entry, sizeof(void*), VPROT_READWRITE);
	*(void**)entry = hook;
	vprotect(entry, sizeof(void*), VPROT_READWRITE);
}

EXPORT int InstallNetHooks(void* filterVTable, void* sendNetVTable, NetMsgCallback cb)
{
	if (g_installed) return 0; g_callback = cb;
	if (filterVTable) {
		g_filterHook.entry = (void**)((uint8_t*)filterVTable + 0);
		g_filterHook.original = *(void**)g_filterHook.entry;
		vprotect(g_filterHook.entry, sizeof(void*), VPROT_READWRITE);
		*(void**)g_filterHook.entry = (void*)Hook_FilterMessage;
		vprotect(g_filterHook.entry, sizeof(void*), VPROT_READWRITE);
	}
	if (sendNetVTable) {
		g_sendHook.entry = (void**)((uint8_t*)sendNetVTable + 15 * sizeof(void*));
		g_sendHook.original = *(void**)g_sendHook.entry;
		vprotect(g_sendHook.entry, sizeof(void*), VPROT_READWRITE);
		*(void**)g_sendHook.entry = (void*)Hook_SendNetMessage;
		vprotect(g_sendHook.entry, sizeof(void*), VPROT_READWRITE);
	}
	g_installed = true; return 1;
}

EXPORT void RemoveNetHooks()
{
	if (!g_installed) return;
	VTableHook* hooks[] = {&g_filterHook, &g_sendHook};
	for (int i = 0; i < 2; i++) { auto* h = hooks[i]; if (h->original) { vprotect(h->entry, sizeof(void*), VPROT_READWRITE); *(void**)h->entry = h->original; vprotect(h->entry, sizeof(void*), VPROT_READWRITE); } }
	g_installed = false; g_callback = nullptr;
}

EXPORT int EnumerateConVars(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<32) return 0;
	auto findBase = VCall<void*(*)(void*,const char*)>(icvarPtr, 17);
	static const char* names[]={"sv_cheats","sv_accelerate","sv_airaccelerate","sv_gravity","sv_friction","sv_maxspeed","sv_stopspeed","sv_maxvelocity","sv_jump_impulse","mp_timelimit","mp_roundtime","mp_startmoney","mp_maxmoney","mp_freezetime","mp_buytime","mp_c4timer","mp_halftime","mp_autokick","mp_autoteambalance","mp_friendlyfire","hostname","rcon_password","sv_password","sv_region","sv_tags","tv_enable","bot_quota","bot_difficulty","sv_alltalk","sv_deadtalk","sv_voiceenable","sv_lan","sv_allow_votes","sv_infinite_ammo","sv_regeneration_force_on","sv_showimpacts","sv_showimpacts_time",nullptr};
	int off=snprintf(buffer,bufferSize,"[");
	for(int i=0;names[i];i++){auto*cmd=(ConCmdBase*)findBase(icvarPtr,names[i]);if(!cmd)continue;const char*name=*(const char**)((uint8_t*)cmd+8);const char*desc=*(const char**)((uint8_t*)cmd+32);const char*def=*(const char**)((uint8_t*)cmd+72);if(off>1)buffer[off++]=',';off+=snprintf(buffer+off,bufferSize-off,"{\"name\":\"%s\",\"type\":\"%s\",\"default\":\"%s\",\"flags\":%llu,\"desc\":\"%s\"}",name?name:"?",def?"convar":"cmd",def?def:"",cmd->flags,desc?desc:"");if(off>=bufferSize-256)break;}
	off+=snprintf(buffer+off,bufferSize-off,"]");return off;
}

EXPORT int EnumerateCommands(void* icvarPtr, char* buffer, int bufferSize)
{
	if (!icvarPtr||!buffer||bufferSize<32) return 0;
	auto findBase = VCall<void*(*)(void*,const char*)>(icvarPtr, 17);
	static const char* cmds[]={"sv_cheats","mp_restartgame","mp_warmup_start","mp_warmup_end","changelevel","map","kick","kickid","status","ping","bot_add","bot_kick","say","say_team","exec","echo","find","help","cvarlist","ent_create","ent_remove","ent_fire","give","noclip","god","kill",nullptr};
	int off=snprintf(buffer,bufferSize,"[");
	for(int i=0;cmds[i];i++){auto*cmd=(ConCmdBase*)findBase(icvarPtr,cmds[i]);if(!cmd)continue;const char*name=*(const char**)((uint8_t*)cmd+8);const char*desc=*(const char**)((uint8_t*)cmd+32);if(off>1)buffer[off++]=',';off+=snprintf(buffer+off,bufferSize-off,"{\"name\":\"%s\",\"flags\":%llu,\"desc\":\"%s\"}",name?name:"?",cmd->flags,desc?desc:"");if(off>=bufferSize-256)break;}
	off+=snprintf(buffer+off,bufferSize-off,"]");return off;
}

EXPORT int UnlockAll(void* icvarPtr)
{
	if(!icvarPtr)return 0;
	auto findBase = VCall<void*(*)(void*,const char*)>(icvarPtr,17);
	static const char* names[]={"sv_cheats","sv_showimpacts","sv_showimpacts_time","sv_alltalk","mp_freezetime","mp_timelimit","mp_maxmoney","sv_infinite_ammo",nullptr};
	int u=0;for(int i=0;names[i];i++){auto*cmd=(ConCmdBase*)findBase(icvarPtr,names[i]);if(cmd){cmd->flags&=~(FCVAR_HIDDEN|FCVAR_DEVELOPMENT_ONLY);u++;}}return u;
}

EXPORT int EnumerateStringTables(void* containerPtr, char* buffer, int bufferSize)
{
	if (!containerPtr||!buffer||bufferSize<32) return 0;
	auto findById = VCall<void*(*)(void*,int)>(containerPtr, 6);
	int off=snprintf(buffer,bufferSize,"[");bool first=true;
	for(int id=0;id<64;id++){void* t=findById(containerPtr,id);if(!t)continue;int num=*(int*)((uint8_t*)t+16);const char* name=*(const char**)((uint8_t*)t+0);if(!name)name=*(const char**)((uint8_t*)t+32);if(!name)name="?";if(!first)buffer[off++]=',';first=false;off+=snprintf(buffer+off,bufferSize-off,"{\"id\":%d,\"name\":\"%s\",\"numStrings\":%d}",id,name,num);if(off>=bufferSize-256)break;}
	off+=snprintf(buffer+off,bufferSize-off,"]");return off;
}

} // extern "C"