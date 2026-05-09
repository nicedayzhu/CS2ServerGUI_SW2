/**
 * CS2ServerGUI Native Companion DLL
 * Provides: CServerSideClient vtable hook for net message interception
 * C# passes pointers, this DLL installs hooks with callbacks
 */

#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#include <cstdint>
#include <cstdio>

#ifdef __cplusplus
extern "C" {
#endif

// ===== Callback types =====
typedef void (*NetMsgCallback)(int direction, int msgId, const char* name, const char* data, int playerId, const char* senderName);

// ===== State =====
static NetMsgCallback g_callback = nullptr;
static bool g_hooksInstalled = false;

struct VTableHook {
	void* m_entry;
	void* m_original;
};

static VTableHook g_filterHook;
static VTableHook g_sendHook;

// ===== Hook trampolines =====
// These match the original CServerSideClient vtable signatures:
//   FilterMessage: bool(void* pThis, void* pMsg, void* pNetChan)
//   SendNetMessage: bool(void* pThis, void* pMsg, int bufType)

static bool Hook_FilterMessage(void* pThis, void* pMsg, void* pNetChan)
{
	// msgId is at offset 0 of the protobuf message binding info
	// CNetMessage layout: vtable(8) + members(40), then protobuf at +48
	void* protoBuf = (uint8_t*)pMsg + 48;
	
	// Read message ID from the CNetMessage (offset 16 = m_MessageId in NetMessageInfo)
	int msgId = *(int*)((uint8_t*)pMsg + 16);
	
	// Try to parse message - use minimal info
	char buf[1024] = {};
	snprintf(buf, sizeof(buf), "msgId=%d ptr=0x%p", msgId, protoBuf);
	
	if (g_callback)
		g_callback(0, msgId, "", buf, 0, "");

	// Call original
	typedef bool (*OrigFn)(void*, void*, void*);
	OrigFn orig = (OrigFn)g_filterHook.m_original;
	return orig ? orig(pThis, pMsg, pNetChan) : true;
}

static bool Hook_SendNetMessage(void* pThis, void* pMsg, int bufType)
{
	int msgId = *(int*)((uint8_t*)pMsg + 16);
	void* protoBuf = (uint8_t*)pMsg + 48;
	
	char buf[128] = {};
	snprintf(buf, sizeof(buf), "msgId=%d", msgId);
	
	if (g_callback)
		g_callback(1, msgId, "", buf, 0, "");

	typedef bool (*OrigFn)(void*, void*, int);
	OrigFn orig = (OrigFn)g_sendHook.m_original;
	return orig ? orig(pThis, pMsg, bufType) : true;
}

// ===== Install/Remove hooks =====
__declspec(dllexport) int InstallNetHooks(void* filterVTable, void* sendNetVTable, NetMsgCallback callback)
{
	if (g_hooksInstalled) return 0;
	g_callback = callback;

	// Hook FilterMessage at vtable index 0
	if (filterVTable)
	{
		g_filterHook.m_entry = (void**)((uint8_t*)filterVTable + 0 * sizeof(void*));
		g_filterHook.m_original = *(void**)g_filterHook.m_entry;
		DWORD old;
		VirtualProtect(g_filterHook.m_entry, sizeof(void*), PAGE_READWRITE, &old);
		*(void**)g_filterHook.m_entry = (void*)Hook_FilterMessage;
		VirtualProtect(g_filterHook.m_entry, sizeof(void*), old, &old);
	}

	// Hook SendNetMessage at vtable index 15
	if (sendNetVTable)
	{
		g_sendHook.m_entry = (void**)((uint8_t*)sendNetVTable + 15 * sizeof(void*));
		g_sendHook.m_original = *(void**)g_sendHook.m_entry;
		DWORD old;
		VirtualProtect(g_sendHook.m_entry, sizeof(void*), PAGE_READWRITE, &old);
		*(void**)g_sendHook.m_entry = (void*)Hook_SendNetMessage;
		VirtualProtect(g_sendHook.m_entry, sizeof(void*), old, &old);
	}

	g_hooksInstalled = true;
	return 1;
}

__declspec(dllexport) void RemoveNetHooks()
{
	if (!g_hooksInstalled) return;

	if (g_filterHook.m_original)
	{
		DWORD old;
		VirtualProtect(g_filterHook.m_entry, sizeof(void*), PAGE_READWRITE, &old);
		*(void**)g_filterHook.m_entry = g_filterHook.m_original;
		VirtualProtect(g_filterHook.m_entry, sizeof(void*), old, &old);
	}

	if (g_sendHook.m_original)
	{
		DWORD old;
		VirtualProtect(g_sendHook.m_entry, sizeof(void*), PAGE_READWRITE, &old);
		*(void**)g_sendHook.m_entry = g_sendHook.m_original;
		VirtualProtect(g_sendHook.m_entry, sizeof(void*), old, &old);
	}

	g_hooksInstalled = false;
	g_callback = nullptr;
}

#ifdef __cplusplus
}
#endif

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID)
{
	if (reason == DLL_PROCESS_DETACH)
		RemoveNetHooks();
	return TRUE;
}
