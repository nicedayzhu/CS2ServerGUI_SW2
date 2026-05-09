using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class ConVarDumperService
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<string, ConVarInfo> _conVars = new();
    private readonly ConcurrentDictionary<string, ConCommandInfo> _commands = new();
    private bool _listening;

    public ConVarDumperService(ISwiftlyCore core)
    {
        _core = core;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.ConVarDumper");
    }

    public void StartListening()
    {
        if (_listening) return;
        _listening = true;

        // Bootstrap with known convars
        foreach (var name in KnownConVars)
        {
            try
            {
                var cv = _core.ConVar.FindAsString(name);
                if (cv != null)
                    _conVars.TryAdd(name, ToConVarInfo(cv));
            }
            catch { }
        }

        // Listen for new convar/command creation
        _core.Event.OnConVarCreated += OnConVarCreated;
        _core.Event.OnConCommandCreated += OnConCommandCreated;
    }

    public void StopListening()
    {
        _core.Event.OnConVarCreated -= OnConVarCreated;
        _core.Event.OnConCommandCreated -= OnConCommandCreated;
        _listening = false;
    }

    private void OnConVarCreated(SwiftlyS2.Shared.Events.IOnConVarCreated evt)
    {
        try
        {
            var cv = _core.ConVar.FindAsString(evt.ConVarName);
            if (cv != null)
                _conVars.TryAdd(evt.ConVarName, ToConVarInfo(cv));
        }
        catch { }
    }

    private void OnConCommandCreated(SwiftlyS2.Shared.Events.IOnConCommandCreated evt)
    {
        try
        {
            _commands.TryAdd(evt.CommandName, new ConCommandInfo
            {
                Name = evt.CommandName,
                Flags = "",
                Description = ""
            });
        }
        catch { }
    }

    public List<ConVarInfo> GetAllConVars()
    {
        var list = _conVars.Values.ToList();
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    public List<ConCommandInfo> GetAllCommands()
    {
        var list = _commands.Values.ToList();
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    private static ConVarInfo ToConVarInfo(IConVar cv)
    {
        return new ConVarInfo
        {
            Name = cv.Name,
            Type = DetectType(cv),
            DefaultValue = cv.DefaultValueAsString ?? "",
            Flags = FormatFlags(cv.Flags),
            Description = cv.HelpText ?? ""
        };
    }

    private static string DetectType(IConVar cv)
    {
        try
        {
            var v = cv.ValueAsString;
            if (int.TryParse(v, out _)) return "int";
            if (float.TryParse(v, out _)) return "float";
            if (bool.TryParse(v, out _)) return "bool";
            return "string";
        }
        catch { return "unknown"; }
    }

    public static string FormatFlags(ConvarFlags flags)
    {
        var parts = new List<string>();
        if ((flags & ConvarFlags.LINKED_COMMAND) != 0) parts.Add("LINKED_COMMAND");
        if ((flags & ConvarFlags.DEVELOPMENT_ONLY) != 0) parts.Add("DEVELOPMENT_ONLY");
        if ((flags & ConvarFlags.GAMEDLL) != 0) parts.Add("GAMEDLL");
        if ((flags & ConvarFlags.CLIENTDLL) != 0) parts.Add("CLIENTDLL");
        if ((flags & ConvarFlags.HIDDEN) != 0) parts.Add("HIDDEN");
        if ((flags & ConvarFlags.PROTECTED) != 0) parts.Add("PROTECTED");
        if ((flags & ConvarFlags.SPONLY) != 0) parts.Add("SPONLY");
        if ((flags & ConvarFlags.ARCHIVE) != 0) parts.Add("ARCHIVE");
        if ((flags & ConvarFlags.NOTIFY) != 0) parts.Add("NOTIFY");
        if ((flags & ConvarFlags.USERINFO) != 0) parts.Add("USERINFO");
        if ((flags & ConvarFlags.CHEAT) != 0) parts.Add("CHEAT");
        if ((flags & ConvarFlags.REPLICATED) != 0) parts.Add("REPLICATED");
        if ((flags & ConvarFlags.DEMO) != 0) parts.Add("DEMO");
        if ((flags & ConvarFlags.DONTRECORD) != 0) parts.Add("DONTRECORD");
        if ((flags & ConvarFlags.RELEASE) != 0) parts.Add("RELEASE");
        if ((flags & ConvarFlags.DEFENSIVE) != 0) parts.Add("DEFENSIVE");
        if (parts.Count == 0) parts.Add("NONE");
        return string.Join(" | ", parts);
    }

    private static readonly string[] KnownConVars = new[]
    {
        "sv_cheats", "sv_accelerate", "sv_airaccelerate", "sv_autobunnyhopping",
        "sv_enablebunnyhopping", "sv_gravity", "sv_friction", "sv_maxspeed",
        "sv_stopspeed", "sv_maxvelocity", "sv_jump_impulse",
        "mp_autokick", "mp_autoteambalance", "mp_buytime", "mp_c4timer",
        "mp_friendlyfire", "mp_freezetime", "mp_halftime", "mp_match_can_clinch",
        "mp_maxmoney", "mp_maxrounds", "mp_roundtime", "mp_startmoney",
        "mp_timelimit", "mp_winlimit", "mp_warmup_time", "mp_restartgame",
        "hostname", "rcon_password", "sv_password", "sv_region",
        "sv_tags", "tv_enable", "bot_quota", "bot_difficulty",
        "cash_player_bomb_defused", "cash_player_bomb_planted",
        "cash_player_get_killed", "cash_player_killed_enemy_default",
        "cash_team_elimination_bomb_map", "cash_team_loser_bonus",
        "cash_team_win_by_defusing_bomb", "cash_team_win_by_hostage_rescue",
        "sv_hibernate_when_empty", "sv_lan", "sv_allow_votes",
        "sv_competitive_minspec", "sv_infinite_ammo", "sv_regeneration_force_on",
        "sv_showimpacts", "sv_showimpacts_time", "sv_skyname",
        "sv_voiceenable", "sv_alltalk", "sv_deadtalk",
        "bot_stop", "mp_weapons_allow_typecount",
        "mp_team_intro_time", "mp_limitteams",
        "sv_full_alltalk", "sv_talk_enemy_dead", "sv_talk_enemy_living",
        "sv_mincmdrate", "sv_minupdaterate", "sv_maxcmdrate",
        "sv_maxupdaterate", "sv_client_predict",
        "net_chan_limit_msec", "sv_clockcorrection_msecs",
        "mp_ct_default_melee", "mp_ct_default_secondary", "mp_ct_default_primary",
        "mp_t_default_melee", "mp_t_default_secondary", "mp_t_default_primary",
        "mp_anyone_can_pickup_c4", "mp_defuser_allocation",
        "sv_occlude_players", "sv_forcepreload", "sv_visiblemaxplayers",
        "sv_disable_observer_interpolation", "sv_steamauth_enforce",
        "sv_hibernate_postgame_delay",
    };
}
