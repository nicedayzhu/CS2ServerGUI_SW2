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

    public ConVarDumperService(ISwiftlyCore core, NativeCore? native = null)
    {
        _core = core;
        _native = native;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.ConVarDumper");
    }

    public List<ConVarInfo> GetAllConVars()
    {
        // Try native enumeration first
        var nativeJson = _native?.GetConVarsJson();
        if (!string.IsNullOrEmpty(nativeJson) && nativeJson != "[]")
        {
            return ParseNativeConVars(nativeJson);
        }

        // Fallback to known list
        return GetKnownConVars();
    }

    public List<ConCommandInfo> GetAllCommands()
    {
        var nativeJson = _native?.GetCommandsJson();
        if (!string.IsNullOrEmpty(nativeJson) && nativeJson != "[]")
        {
            return ParseNativeCommands(nativeJson);
        }
        return GetKnownCommands();
    }

    private List<ConVarInfo> ParseNativeConVars(string json)
    {
        var result = new List<ConVarInfo>();
        try
        {
            var arr = System.Text.Json.JsonSerializer.Deserialize<List<System.Text.Json.JsonElement>>(json);
            if (arr == null) return result;
            foreach (var item in arr)
            {
            result.Add(new ConVarInfo
            {
                Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Type = item.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "",
                DefaultValue = item.TryGetProperty("default", out var d) ? d.GetString() ?? "" : "",
                Flags = item.TryGetProperty("flags", out var f) && f.TryGetUInt64(out var fv) ? FormatConVarFlags(fv) : "",
                Description = item.TryGetProperty("desc", out var desc) ? desc.GetString() ?? "" : ""
            });
            }
        }
        catch { }
        return result;
    }

    private List<ConCommandInfo> ParseNativeCommands(string json)
    {
        var result = new List<ConCommandInfo>();
        try
        {
            var arr = System.Text.Json.JsonSerializer.Deserialize<List<System.Text.Json.JsonElement>>(json);
            if (arr == null) return result;
            foreach (var item in arr)
            {
            result.Add(new ConCommandInfo
            {
                Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Flags = item.TryGetProperty("flags", out var f) && f.TryGetUInt64(out var fv) ? FormatConVarFlags(fv) : "",
                Description = item.TryGetProperty("desc", out var d) ? d.GetString() ?? "" : ""
            });
            }
        }
        catch { }
        return result;
    }

    private List<ConVarInfo> GetKnownConVars()
    {
        var result = new List<ConVarInfo>();
        foreach (var name in KnownConVarList)
        {
            try
            {
                var cv = _core.ConVar.FindAsString(name);
                if (cv == null) continue;
                result.Add(new ConVarInfo { Name = cv.Name, Type = "convar", DefaultValue = cv.DefaultValueAsString ?? "", Flags = FormatConVarFlags((ulong)cv.Flags), Description = cv.HelpText ?? "" });
            }
            catch { }
        }
        return result;
    }

    private List<ConCommandInfo> GetKnownCommands() { return new(); }

    public static string FormatConVarFlags(ulong flags)
    {
        var parts = new List<string>();
        if ((flags & 0x001) != 0) parts.Add("LINKED");
        if ((flags & 0x002) != 0) parts.Add("DEVONLY");
        if ((flags & 0x004) != 0) parts.Add("GAMEDLL");
        if ((flags & 0x008) != 0) parts.Add("CLIENTDLL");
        if ((flags & 0x010) != 0) parts.Add("HIDDEN");
        if ((flags & 0x020) != 0) parts.Add("PROTECTED");
        if ((flags & 0x040) != 0) parts.Add("SPONLY");
        if ((flags & 0x080) != 0) parts.Add("ARCHIVE");
        if ((flags & 0x100) != 0) parts.Add("NOTIFY");
        if ((flags & 0x200) != 0) parts.Add("USERINFO");
        if ((flags & 0x4000) != 0) parts.Add("CHEAT");
        if ((flags & 0x2000) != 0) parts.Add("REPLICATED");
        if ((flags & 0x100000000) != 0) parts.Add("DEFENSIVE");
        return parts.Count > 0 ? string.Join(" | ", parts) : "NONE";
    }

    private static readonly string[] KnownConVarList = { "sv_cheats","sv_gravity","sv_maxspeed","hostname","mp_timelimit","mp_roundtime","mp_startmoney","mp_maxmoney","sv_alltalk","sv_deadtalk","bot_quota" };
}
