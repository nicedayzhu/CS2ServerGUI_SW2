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
        "sv_deadtalk",
        "sv_full_alltalk",
        "sv_talk_enemy_dead",
        "sv_talk_enemy_living",
        "sv_auto_full_alltalk",
        "mp_freezetime",
        "mp_timelimit",
        "mp_maxmoney",
        "sv_infinite_ammo",
        "sv_accelerate",
        "sv_airaccelerate",
        "sv_autobunnyhopping",
        "sv_enablebunnyhopping",
        "sv_gravity",
        "sv_friction",
        "sv_maxspeed",
        "sv_maxvelocity",
        "sv_jump_impulse",
        "sv_regeneration_force_on",
        "sv_voiceenable",
        "mp_autokick",
        "mp_autoteambalance",
        "mp_buytime",
        "mp_c4timer",
        "mp_friendlyfire",
        "mp_halftime",
        "mp_match_can_clinch",
        "mp_maxrounds",
        "mp_roundtime",
        "mp_startmoney",
        "mp_warmup_time",
        "mp_restartgame",
        "mp_teamname_1",
        "mp_teamname_2",
        "mp_players_on_team",
        "mp_humanteam",
        "mp_limitteams",
        "bot_quota",
        "bot_difficulty",
        "bot_stop",
        "bot_kick",
        "sv_hibernate_when_empty",
        "sv_lan",
        "sv_allow_votes",
        "sv_disable_radar",
        "sv_occlude_players",
        "sv_visiblemaxplayers",
        "sv_steamauth_enforce",
        "sv_competitive_minspec",
        "net_chan_limit_msec",
        "sv_clockcorrection_msecs",
        "mp_weapons_allow_typecount",
        "mp_defuser_allocation",
        "mp_anyone_can_pickup_c4",
    };
}
