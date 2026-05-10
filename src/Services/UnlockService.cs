using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class UnlockService
{
    private readonly ISwiftlyCore _core;

    public UnlockService(ISwiftlyCore core)
    {
        _core = core;
    }

    public UnlockResult UnlockAllCommands()
    {
        int unlocked = 0;
        foreach (var name in new[] { "sv_cheats","sv_showimpacts","sv_showimpacts_time","sv_alltalk","mp_freezetime","mp_timelimit","mp_maxmoney","sv_infinite_ammo" })
        {
            try
            {
                var cv = _core.ConVar.FindAsString(name);
                if (cv != null) { cv.Flags &= ~(ConvarFlags.HIDDEN | ConvarFlags.DEVELOPMENT_ONLY); unlocked++; }
            }
            catch { }
        }
        return new UnlockResult { Success = unlocked > 0, CommandsUnlocked = unlocked, ConvarsUnlocked = unlocked, Message = $"Unlocked {unlocked}" };
    }

    public UnlockResult UnlockAllConVars() => UnlockAllCommands();
}
