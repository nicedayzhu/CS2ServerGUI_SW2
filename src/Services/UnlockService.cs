using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class UnlockService
{
    private readonly ISwiftlyCore _core;
    private readonly NativeCore? _native;
    private const ulong FlagsToRemove = 0x10UL | 0x2UL | 0x1_0000_0000UL;

    public UnlockService(ISwiftlyCore core, NativeCore? native = null)
    {
        _core = core;
        _native = native;
    }

    public UnlockResult UnlockAllCommands()
    {
        var nativeUnlocked = _native?.UnlockCommands();
        if (nativeUnlocked.HasValue)
        {
            return new UnlockResult
            {
                Success = nativeUnlocked.Value >= 0,
                CommandsUnlocked = nativeUnlocked.Value,
                ConvarsUnlocked = 0,
                Message = $"Unlocked {nativeUnlocked.Value} commands"
            };
        }

        var unlocked = 0;
        foreach (var name in KnownNames)
        {
            try
            {
                var cv = _core.ConVar.FindAsString(name);
                if (cv == null)
                    continue;

                var before = (ulong)cv.Flags;
                cv.Flags = (ConvarFlags)(before & ~FlagsToRemove);
                if ((ulong)cv.Flags != before)
                    unlocked++;
            }
            catch { }
        }

        return new UnlockResult
        {
            Success = unlocked > 0,
            CommandsUnlocked = unlocked,
            ConvarsUnlocked = 0,
            Message = $"Unlocked {unlocked} commands (fallback mode)"
        };
    }

    public UnlockResult UnlockAllConVars()
    {
        var nativeUnlocked = _native?.UnlockConVars();
        if (nativeUnlocked.HasValue)
        {
            return new UnlockResult
            {
                Success = nativeUnlocked.Value >= 0,
                CommandsUnlocked = 0,
                ConvarsUnlocked = nativeUnlocked.Value,
                Message = $"Unlocked {nativeUnlocked.Value} convars"
            };
        }

        var unlocked = 0;
        foreach (var name in KnownNames)
        {
            try
            {
                var cv = _core.ConVar.FindAsString(name);
                if (cv == null)
                    continue;

                var before = (ulong)cv.Flags;
                cv.Flags = (ConvarFlags)(before & ~FlagsToRemove);
                if ((ulong)cv.Flags != before)
                    unlocked++;
            }
            catch { }
        }

        return new UnlockResult
        {
            Success = unlocked > 0,
            CommandsUnlocked = 0,
            ConvarsUnlocked = unlocked,
            Message = $"Unlocked {unlocked} convars (fallback mode)"
        };
    }

    private static readonly string[] KnownNames =
    {
        "sv_cheats",
        "sv_showimpacts",
        "sv_showimpacts_time",
        "sv_alltalk",
        "mp_freezetime",
        "mp_timelimit",
        "mp_maxmoney",
        "sv_infinite_ammo"
    };
}
