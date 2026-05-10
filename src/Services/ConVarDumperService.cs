using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class ConVarDumperService
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _log;

    public ConVarDumperService(ISwiftlyCore core)
    {
        _core = core;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.ConVarDumper");
    }

    public List<ConVarInfo> GetAllConVars()
    {
        var result = new List<ConVarInfo>();
        foreach (var name in KnownConVarList)
        {
            try
            {
                var cv = _core.ConVar.FindAsString(name);
                if (cv == null) continue;
                result.Add(new ConVarInfo { Name = cv.Name, Type = "convar", DefaultValue = cv.DefaultValueAsString ?? "", Flags = FormatFlags(cv.Flags), Description = cv.HelpText ?? "" });
            }
            catch { }
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    public List<ConCommandInfo> GetAllCommands()
    {
        var result = new List<ConCommandInfo>();
        foreach (var name in KnownCommandList)
        {
            try
            {
                var cv = _core.ConVar.FindAsString(name);
                result.Add(new ConCommandInfo { Name = name, Flags = cv != null ? FormatFlags(cv.Flags) : "", Description = cv?.HelpText ?? "" });
            }
            catch { }
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    public static string FormatFlags(ConvarFlags flags)
    {
        var parts = new List<string>();
        if ((flags & ConvarFlags.LINKED_COMMAND) != 0) parts.Add("LINKED");
        if ((flags & ConvarFlags.DEVELOPMENT_ONLY) != 0) parts.Add("DEVONLY");
        if ((flags & ConvarFlags.GAMEDLL) != 0) parts.Add("GAMEDLL");
        if ((flags & ConvarFlags.CLIENTDLL) != 0) parts.Add("CLIENTDLL");
        if ((flags & ConvarFlags.HIDDEN) != 0) parts.Add("HIDDEN");
        if ((flags & ConvarFlags.PROTECTED) != 0) parts.Add("PROTECTED");
        if ((flags & ConvarFlags.SPONLY) != 0) parts.Add("SPONLY");
        if ((flags & ConvarFlags.ARCHIVE) != 0) parts.Add("ARCHIVE");
        if ((flags & ConvarFlags.NOTIFY) != 0) parts.Add("NOTIFY");
        if ((flags & ConvarFlags.CHEAT) != 0) parts.Add("CHEAT");
        if ((flags & ConvarFlags.REPLICATED) != 0) parts.Add("REPLICATED");
        if ((flags & ConvarFlags.DEMO) != 0) parts.Add("DEMO");
        if ((flags & ConvarFlags.DONTRECORD) != 0) parts.Add("DONTRECORD");
        if ((flags & ConvarFlags.RELEASE) != 0) parts.Add("RELEASE");
        if ((flags & ConvarFlags.DEFENSIVE) != 0) parts.Add("DEFENSIVE");
        return parts.Count > 0 ? string.Join(" | ", parts) : "NONE";
    }

    private static readonly string[] KnownConVarList = {
        "sv_cheats","sv_accelerate","sv_airaccelerate","sv_gravity","sv_friction","sv_maxspeed","sv_stopspeed",
        "sv_maxvelocity","sv_jump_impulse","mp_timelimit","mp_roundtime","mp_startmoney","mp_maxmoney",
        "mp_freezetime","mp_buytime","mp_c4timer","mp_halftime","mp_autokick","mp_autoteambalance",
        "mp_friendlyfire","hostname","rcon_password","sv_password","sv_region","sv_tags","tv_enable",
        "bot_quota","bot_difficulty","sv_alltalk","sv_deadtalk","sv_voiceenable","sv_lan","sv_allow_votes",
        "sv_infinite_ammo","sv_regeneration_force_on","sv_showimpacts","sv_showimpacts_time",
    };

    private static readonly string[] KnownCommandList = {
        "sv_cheats","mp_restartgame","mp_warmup_start","mp_warmup_end","changelevel","map","kick","kickid",
        "status","ping","bot_add","bot_kick","say","say_team","exec","echo","find","help","cvarlist",
        "ent_create","ent_remove","ent_fire","give","noclip","god","kill",
    };
}
