using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Convars;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class ConVarDumperService
{
    private readonly ISwiftlyCore _core;
    private readonly NativeCore? _native;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<string, ConVarInfo> _conVars = new();
    private readonly ConcurrentDictionary<string, ConCommandInfo> _commands = new();
    private bool _listening;

    public ConVarDumperService(ISwiftlyCore core, NativeCore? native = null)
    {
        _core = core;
        _native = native;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.ConVarDumper");
    }

    public void StartListening()
    {
        if (_listening) return;
        _listening = true;

        // Bootstrap with comprehensive known list
        foreach (var name in KnownConVarList)
        {
            try { var cv = _core.ConVar.FindAsString(name); if (cv != null) _conVars.TryAdd(name, new ConVarInfo { Name = cv.Name, Type = "convar", DefaultValue = cv.DefaultValueAsString ?? "", Flags = FormatFlags(cv.Flags), Description = cv.HelpText ?? "" }); }
            catch { }
        }
        foreach (var name in KnownCommandList)
        {
            try { var cv = _core.ConVar.FindAsString(name); _commands.TryAdd(name, new ConCommandInfo { Name = name, Flags = cv != null ? FormatFlags(cv.Flags) : "", Description = cv?.HelpText ?? "" }); }
            catch { }
        }

        // Dynamic listeners for runtime-registered convars/commands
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
            if (cv != null) _conVars.TryAdd(evt.ConVarName, new ConVarInfo { Name = cv.Name, Type = "convar", DefaultValue = cv.DefaultValueAsString ?? "", Flags = FormatFlags(cv.Flags), Description = cv.HelpText ?? "" });
        }
        catch { }
    }

    private void OnConCommandCreated(SwiftlyS2.Shared.Events.IOnConCommandCreated evt)
    {
        try
        {
            _commands.TryAdd(evt.CommandName, new ConCommandInfo { Name = evt.CommandName, Flags = "", Description = "" });
        }
        catch { }
    }

    public List<ConVarInfo> GetAllConVars()
    {
        // Try native full iteration first
        var nativeJson = _native?.GetAllConVarsJson();
        if (!string.IsNullOrEmpty(nativeJson) && nativeJson.Length > 4 && nativeJson != "[]")
        {
            var result = new List<ConVarInfo>();
            try
            {
                using var doc = JsonDocument.Parse(nativeJson);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    // Native DLL uses "description" (not "desc") and "flagsRaw" (uint64) + "flags" (string)
                    // We prefer flagsRaw for our own formatting; fall back to "flags" string if only that is present.
                    var name = item.GetProperty("name").GetString() ?? "";
                    var type = item.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                    var defaultValue = item.TryGetProperty("default", out var dv) ? dv.GetString() ?? "" : "";
                    var description = "";
                    if (item.TryGetProperty("description", out var desc)) description = desc.GetString() ?? "";
                    else if (item.TryGetProperty("desc", out var desc2)) description = desc2.GetString() ?? "";

                    string flagsStr;
                    if (item.TryGetProperty("flagsRaw", out var flagsRaw) && flagsRaw.ValueKind == JsonValueKind.Number)
                        flagsStr = FormatFromRaw(flagsRaw.GetUInt64());
                    else if (item.TryGetProperty("flags", out var flagsProp))
                    {
                        if (flagsProp.ValueKind == JsonValueKind.Number)
                            flagsStr = FormatFromRaw(flagsProp.GetUInt64());
                        else
                            flagsStr = flagsProp.GetString() ?? "";
                    }
                    else
                        flagsStr = "";

                    result.Add(new ConVarInfo { Name = name, Type = type, DefaultValue = defaultValue, Flags = flagsStr, Description = description });
                }
                result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                return result;
            }
            catch (Exception ex) { _log.LogWarning(ex, "Failed to parse native convar JSON"); }
        }

        // Fallback: event-accumulated list
        var list = _conVars.Values.ToList();
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    public List<ConCommandInfo> GetAllCommands()
    {
        var nativeJson = _native?.GetAllCommandsJson();
        if (!string.IsNullOrEmpty(nativeJson) && nativeJson.Length > 4 && nativeJson != "[]")
        {
            var result = new List<ConCommandInfo>();
            try
            {
                using var doc = JsonDocument.Parse(nativeJson);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString() ?? "";
                    var description = "";
                    if (item.TryGetProperty("description", out var desc)) description = desc.GetString() ?? "";
                    else if (item.TryGetProperty("desc", out var desc2)) description = desc2.GetString() ?? "";

                    string flagsStr;
                    if (item.TryGetProperty("flagsRaw", out var flagsRaw) && flagsRaw.ValueKind == JsonValueKind.Number)
                        flagsStr = FormatFromRaw(flagsRaw.GetUInt64());
                    else if (item.TryGetProperty("flags", out var flagsProp))
                    {
                        if (flagsProp.ValueKind == JsonValueKind.Number)
                            flagsStr = FormatFromRaw(flagsProp.GetUInt64());
                        else
                            flagsStr = flagsProp.GetString() ?? "";
                    }
                    else
                        flagsStr = "";

                    result.Add(new ConCommandInfo { Name = name, Flags = flagsStr, Description = description });
                }
                result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                return result;
            }
            catch (Exception ex)
            {
                // Dump the region around the error for diagnosis
                var pos = 91091;
                var start = Math.Max(0, pos - 60);
                var end = Math.Min(nativeJson.Length, pos + 60);
                _log.LogWarning(ex, "Failed to parse native command JSON (context: [{Context}])", nativeJson[start..end]);
            }
        }
        var list = _commands.Values.ToList();
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    private static string FormatFromRaw(ulong flags)
    {
        var p = new List<string>();
        if ((flags & 0x001) != 0) p.Add("LINKED");
        if ((flags & 0x002) != 0) p.Add("DEVONLY");
        if ((flags & 0x004) != 0) p.Add("GAMEDLL");
        if ((flags & 0x008) != 0) p.Add("CLIENTDLL");
        if ((flags & 0x010) != 0) p.Add("HIDDEN");
        if ((flags & 0x020) != 0) p.Add("PROTECTED");
        if ((flags & 0x040) != 0) p.Add("SPONLY");
        if ((flags & 0x080) != 0) p.Add("ARCHIVE");
        if ((flags & 0x100) != 0) p.Add("NOTIFY");
        if ((flags & 0x4000) != 0) p.Add("CHEAT");
        if ((flags & 0x2000) != 0) p.Add("REPLICATED");
        if ((flags & 0x100000000) != 0) p.Add("DEFENSIVE");
        return p.Count > 0 ? string.Join(" | ", p) : "NONE";
    }

    public static string FormatFlags(ConvarFlags flags)
    {
        var p = new List<string>();
        if ((flags & ConvarFlags.LINKED_COMMAND) != 0) p.Add("LINKED");
        if ((flags & ConvarFlags.DEVELOPMENT_ONLY) != 0) p.Add("DEVONLY");
        if ((flags & ConvarFlags.GAMEDLL) != 0) p.Add("GAMEDLL");
        if ((flags & ConvarFlags.CLIENTDLL) != 0) p.Add("CLIENTDLL");
        if ((flags & ConvarFlags.HIDDEN) != 0) p.Add("HIDDEN");
        if ((flags & ConvarFlags.PROTECTED) != 0) p.Add("PROTECTED");
        if ((flags & ConvarFlags.SPONLY) != 0) p.Add("SPONLY");
        if ((flags & ConvarFlags.ARCHIVE) != 0) p.Add("ARCHIVE");
        if ((flags & ConvarFlags.NOTIFY) != 0) p.Add("NOTIFY");
        if ((flags & ConvarFlags.CHEAT) != 0) p.Add("CHEAT");
        if ((flags & ConvarFlags.REPLICATED) != 0) p.Add("REPLICATED");
        if ((flags & ConvarFlags.DEMO) != 0) p.Add("DEMO");
        if ((flags & ConvarFlags.DONTRECORD) != 0) p.Add("DONTRECORD");
        if ((flags & ConvarFlags.RELEASE) != 0) p.Add("RELEASE");
        if ((flags & ConvarFlags.DEFENSIVE) != 0) p.Add("DEFENSIVE");
        return p.Count > 0 ? string.Join(" | ", p) : "NONE";
    }

    static ConVarDumperService() { }

    private static readonly string[] KnownConVarList = {
        "sv_cheats","sv_accelerate","sv_airaccelerate","sv_autobunnyhopping","sv_enablebunnyhopping",
        "sv_gravity","sv_friction","sv_maxspeed","sv_stopspeed","sv_maxvelocity",
        "sv_jump_impulse","sv_standable_normal","sv_walkable_normal","sv_stepsize",
        "sv_max_allowed_net_graph","sv_clamp_unsafe_velocities","sv_wateraccelerate","sv_waterfriction",
        "mp_autokick","mp_autoteambalance","mp_buytime","mp_c4timer","mp_friendlyfire",
        "mp_freezetime","mp_halftime","mp_match_can_clinch","mp_maxmoney","mp_maxrounds",
        "mp_roundtime","mp_startmoney","mp_timelimit","mp_winlimit","mp_warmup_time","mp_restartgame",
        "hostname","rcon_password","sv_password","sv_region","sv_tags","tv_enable",
        "bot_quota","bot_difficulty","bot_stop","bot_kick",
        "cash_player_bomb_defused","cash_player_bomb_planted","cash_player_damage_hostage",
        "cash_player_get_killed","cash_player_killed_enemy_default","cash_player_killed_enemy_factor",
        "cash_player_killed_hostage","cash_player_killed_teammate","cash_player_rescued_hostage",
        "cash_player_respawn_amount","cash_team_elimination_bomb_map","cash_team_elimination_hostage_map_t",
        "cash_team_elimination_hostage_map_ct","cash_team_hostage_alive","cash_team_hostage_interaction",
        "cash_team_loser_bonus","cash_team_loser_bonus_consecutive_rounds","cash_team_planted_bomb_but_defused",
        "cash_team_rescued_hostage","cash_team_survive_guardian_wave","cash_team_terrorist_win_bomb",
        "cash_team_win_by_defusing_bomb","cash_team_win_by_hostage_rescue","cash_team_win_by_time_running_out_bomb",
        "cash_team_win_by_time_running_out_hostage",
        "sv_hibernate_when_empty","sv_hibernate_postgame_delay","sv_lan","sv_allow_votes",
        "sv_competitive_minspec","sv_disable_radar","sv_ignoregrenaderadio","sv_infinite_ammo",
        "sv_regeneration_force_on","sv_showimpacts","sv_showimpacts_time","sv_skyname",
        "sv_voiceenable","sv_alltalk","sv_deadtalk","sv_full_alltalk","sv_talk_enemy_dead",
        "sv_talk_enemy_living","sv_auto_full_alltalk",
        "cl_cmdrate","cl_updaterate","sv_mincmdrate","sv_minupdaterate","sv_maxcmdrate",
        "sv_maxupdaterate","sv_client_predict","sv_client_min_interp_ratio","sv_client_max_interp_ratio",
        "net_chan_limit_msec","sv_clockcorrection_msecs",
        "mp_ct_default_melee","mp_ct_default_secondary","mp_ct_default_primary","mp_t_default_melee",
        "mp_t_default_secondary","mp_t_default_primary","mp_anyone_can_pickup_c4","mp_defuser_allocation",
        "sv_occlude_players","sv_forcepreload","sv_visiblemaxplayers","sv_disable_observer_interpolation",
        "sv_steamauth_enforce","mp_team_intro_time","mp_teamname_1","mp_teamname_2",
        "mp_players_on_team","mp_humanteam","mp_limitteams","mp_weapons_allow_typecount",
    };

    private static readonly string[] KnownCommandList = {
        "sv_cheats","mp_restartgame","mp_warmup_start","mp_warmup_end","changelevel","map",
        "host_workshop_map","ds_workshop_changelevel","kick","kickid","banid","banip",
        "status","users","ping","bot_add","bot_add_ct","bot_add_t","bot_kick","bot_kill",
        "bot_place","bot_dont_shoot","bot_crouch","bot_knives_only","bot_pistols_only",
        "bot_snipers_only","bot_all_weapons","bot_mimic","bot_stop",
        "say","say_team","exec","echo","find","help","cvarlist","differences","condump","clear",
        "ent_create","ent_remove","ent_remove_all","ent_fire","give","give_and_equip",
        "noclip","god","buddha","sv_rethrow_last_grenade","sv_regeneration",
        "kill","explode","explodevector","setpos","setang","getpos","getpos_exact",
    };
}
