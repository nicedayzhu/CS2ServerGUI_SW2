using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class UnlockService
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _logger;

    public UnlockService(ISwiftlyCore core)
    {
        _core = core;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.UnlockService");
    }

    public UnlockResult UnlockAllCommands()
    {
        var result = new UnlockResult();
        var unlocked = 0;

        try
        {
            var conVars = new[]
            {
                "sv_cheats", "sv_accelerate", "sv_autobunnyhopping", "sv_enablebunnyhopping",
                "sv_gravity", "sv_friction", "sv_maxspeed", "sv_stopspeed",
                "sv_showimpacts", "sv_showimpacts_time", "sv_regeneration_force_on",
                "sv_infinite_ammo", "sv_alltalk", "sv_deadtalk",
                "mp_buytime", "mp_freezetime", "mp_roundtime", "mp_timelimit",
                "mp_warmup_time", "mp_maxmoney", "mp_startmoney",
            };

            foreach (var name in conVars)
            {
                try
                {
                    var convar = _core.ConVar.FindAsString(name);
                    if (convar == null) continue;

                    convar.Flags &= ~(ConvarFlags.HIDDEN | ConvarFlags.DEVELOPMENT_ONLY);
                    unlocked++;
                }
                catch
                {
                }
            }

            result.Success = true;
            result.CommandsUnlocked = unlocked;
            result.ConvarsUnlocked = unlocked;
            result.Message = $"Unlocked {unlocked} convars/commands.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to unlock commands");
            result.Success = false;
            result.Message = $"Error: {ex.Message}";
        }

        return result;
    }

    public UnlockResult UnlockAllConVars()
    {
        return UnlockAllCommands();
    }
}
