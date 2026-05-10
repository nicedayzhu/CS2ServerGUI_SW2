/**
 * CS2ServerGUI Native Companion DLL — minimal version
 * Only handles vtable hook for CServerSideClient
 * No SDK dependency. All enumeration done in C#.
 */
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#define EXPORT __declspec(dllexport)
#define vp_protect(addr,size,old) do { VirtualProtect(addr,size,PAGE_READWRITE,old); } while(0)
#else
#include <unistd.h>
#include <sys/mman.h>
#define EXPORT __attribute__((visibility("default")))
inline void vp_protect(void* addr, size_t size) {
    uintptr_t page = (uintptr_t)addr & ~((uintptr_t)sysconf(_SC_PAGESIZE)-1);
    mprotect((void*)page, size + ((uintptr_t)addr - page), PROT_READ|PROT_WRITE);
}
#endif

extern "C" {

typedef void (*NetMsgCallback)(int direction, int msgId, const char* name, const char* data, int playerId, const char* senderName);

static struct { void* entry; void* original; DWORD oldProt; } g_filterHook, g_sendHook;
static NetMsgCallback g_callback;
static bool g_installed;

// CNetMessage offset: msgId at +16, sender name at +64 of pNetChan
static bool Hook_FilterMessage(void* pThis, void* pMsg, void* pNetChan)
{
	int msgId = *(int*)((uint8_t*)pMsg + 16);
	char sender[128] = {};
	void* namePtr = *(void**)((uint8_t*)pNetChan + 64);
	if (namePtr) {
		for (int i = 0; i < 127; i++) { char c = ((const char*)namePtr)[i]; if (!c) break; sender[i] = c; }
	}
	if (g_callback) g_callback(0, msgId, "", "", 0, sender);
	auto orig = (bool(*)(void*,void*,void*))g_filterHook.original;
	return orig ? orig(pThis, pMsg, pNetChan) : true;
}

static bool Hook_SendNetMessage(void* pThis, void* pMsg, int bufType)
{
	int msgId = *(int*)((uint8_t*)pMsg + 16);
	if (g_callback) g_callback(1, msgId, "", "", 0, "");
	auto orig = (bool(*)(void*,void*,int))g_sendHook.original;
	return orig ? orig(pThis, pMsg, bufType) : true;
}

EXPORT int InstallNetHooks(void* filterVTable, void* sendNetVTable, NetMsgCallback cb)
{
	if (g_installed) return 0;
	g_callback = cb;

	if (filterVTable) {
		g_filterHook.entry = (void**)((uint8_t*)filterVTable);
		g_filterHook.original = *(void**)g_filterHook.entry;
		vp_protect(g_filterHook.entry, 8, &g_filterHook.oldProt);
		*(void**)g_filterHook.entry = (void*)Hook_FilterMessage;
		VirtualProtect(g_filterHook.entry, 8, g_filterHook.oldProt, &g_filterHook.oldProt);
	}
	if (sendNetVTable) {
		g_sendHook.entry = (void**)((uint8_t*)sendNetVTable + 15 * sizeof(void*));
		g_sendHook.original = *(void**)g_sendHook.entry;
		vp_protect(g_sendHook.entry, 8, &g_sendHook.oldProt);
		*(void**)g_sendHook.entry = (void*)Hook_SendNetMessage;
		VirtualProtect(g_sendHook.entry, 8, g_sendHook.oldProt, &g_sendHook.oldProt);
	}
	g_installed = true;
	return 1;
}

EXPORT void RemoveNetHooks()
{
	if (!g_installed) return;
	void* hooks[2][2] = {{g_filterHook.entry, g_filterHook.original}, {g_sendHook.entry, g_sendHook.original}};
	for (int i = 0; i < 2; i++) {
		if (hooks[i][1]) { DWORD old; VirtualProtect(hooks[i][0], 8, PAGE_READWRITE, &old); *(void**)hooks[i][0] = hooks[i][1]; VirtualProtect(hooks[i][0], 8, old, &old); }
	}
	g_installed = false;
	g_callback = nullptr;
}

} // extern "C"