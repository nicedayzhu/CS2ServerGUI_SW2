using System.Text.Json;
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
        try
        {
            var json = _core.ConVar.EnumerateAllConVars();
            if (!string.IsNullOrEmpty(json) && json != "[]" && json.Length > 4)
                return ParseConVarJson(json);
        }
        catch (Exception ex) { _log.LogWarning(ex, "SwiftlyS2 ConVar enumeration failed"); }
        return new();
    }

    public List<ConCommandInfo> GetAllCommands()
    {
        try
        {
            var json = _core.ConVar.EnumerateAllCommands();
            if (!string.IsNullOrEmpty(json) && json != "[]" && json.Length > 4)
                return ParseCommandJson(json);
        }
        catch (Exception ex) { _log.LogWarning(ex, "SwiftlyS2 Command enumeration failed"); }
        return new();
    }

    private static List<ConVarInfo> ParseConVarJson(string json)
    {
        var result = new List<ConVarInfo>();
        using var doc = JsonDocument.Parse(json);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString() ?? "";
            var type = item.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
            var defaultValue = item.TryGetProperty("default", out var dv) ? dv.GetString() ?? "" : "";
            var description = "";
            if (item.TryGetProperty("desc", out var desc)) description = desc.GetString() ?? "";

            string flagsStr = "";
            if (item.TryGetProperty("flags", out var fp))
                flagsStr = fp.ValueKind == JsonValueKind.Number ? FormatFromRaw(fp.GetUInt64()) : (fp.GetString() ?? "");

            result.Add(new ConVarInfo { Name = name, Type = type, DefaultValue = defaultValue, Flags = flagsStr, Description = description });
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    private static List<ConCommandInfo> ParseCommandJson(string json)
    {
        var result = new List<ConCommandInfo>();
        using var doc = JsonDocument.Parse(json);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString() ?? "";
            var description = "";
            if (item.TryGetProperty("desc", out var desc)) description = desc.GetString() ?? "";

            string flagsStr = "";
            if (item.TryGetProperty("flags", out var fp))
                flagsStr = fp.ValueKind == JsonValueKind.Number ? FormatFromRaw(fp.GetUInt64()) : (fp.GetString() ?? "");

            result.Add(new ConCommandInfo { Name = name, Flags = flagsStr, Description = description });
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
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
}
