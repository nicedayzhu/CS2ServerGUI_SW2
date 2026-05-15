using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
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
            return _core.ConVar.EnumerateAllConVars()
                .Select(cv => new ConVarInfo
                {
                    Name = cv.Name,
                    Type = cv.Type,
                    DefaultValue = cv.DefaultValue,
                    Flags = FormatFromRaw(cv.Flags),
                    Description = cv.Description
                })
                .OrderBy(cv => cv.Name, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) { _log.LogWarning(ex, "SwiftlyS2 ConVar enumeration failed"); }
        return new();
    }

    public List<ConCommandInfo> GetAllCommands()
    {
        try
        {
            return _core.ConVar.EnumerateAllCommands()
                .Select(cc => new ConCommandInfo
                {
                    Name = cc.Name,
                    Flags = FormatFromRaw(cc.Flags),
                    Description = cc.Description
                })
                .OrderBy(cc => cc.Name, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) { _log.LogWarning(ex, "SwiftlyS2 Command enumeration failed"); }
        return new();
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
