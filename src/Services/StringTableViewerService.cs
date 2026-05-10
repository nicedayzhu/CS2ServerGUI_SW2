using System.Text.Json;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class StringTableViewerService
{
    private readonly ISwiftlyCore _core;
    private readonly NativeCore? _native;
    private readonly ILogger _logger;

    private static readonly string[] CommonStringTables = new[]
    {
        "userinfo", "modelprecache", "soundprecache", "decalprecache",
        "genericprecache", "ParticleEffectNames", "EffectDispatch",
        "VguiScreen", "Materials", "ExtraParticleFilesTable",
        "MovieAttributes", "SkyboxData", "EntityNames",
        "Scenes", "Scenefilecache", "animdata",
        "CSWeaponData", "WeaponNames",
        "MapPhysics", "MapEntities",
        "instancebaseline", "lightstyles",
    };

    public StringTableViewerService(ISwiftlyCore core, NativeCore? native = null)
    {
        _core = core;
        _native = native;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.StringTable");
    }

    public List<StringTableInfo> GetAllTables()
    {
        // Try native full container enumeration first
        var nativeJson = _native?.GetStringTablesJson();
        if (!string.IsNullOrEmpty(nativeJson) && nativeJson.Length > 4 && nativeJson != "[]")
        {
            var result = new List<StringTableInfo>();
            try
            {
                using var doc = JsonDocument.Parse(nativeJson);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    result.Add(new StringTableInfo
                    {
                        Id = item.GetProperty("id").GetInt32(),
                        Name = item.GetProperty("name").GetString() ?? "",
                        NumStrings = item.GetProperty("numStrings").GetInt32()
                    });
                }
                result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                return result;
            }
            catch { }
        }

        // Fallback: SwiftlyS2 API
        var fallback = new List<StringTableInfo>();
        var seen = new HashSet<string>();
        try
        {
            foreach (var name in CommonStringTables)
            {
                var table = _core.StringTable.FindTable(name);
                if (table != null && seen.Add(table.TableName))
                    fallback.Add(new StringTableInfo { Id = table.TableId, Name = table.TableName, NumStrings = table.NumStrings });
            }
        }
        catch { }
        try
        {
            for (int id = 0; id < 64; id++)
            {
                var table = _core.StringTable.FindTableById(id);
                if (table != null && seen.Add(table.TableName))
                    fallback.Add(new StringTableInfo { Id = table.TableId, Name = table.TableName, NumStrings = table.NumStrings });
            }
        }
        catch { }
        fallback.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return fallback;
    }

    public List<StringEntryInfo> GetTableStrings(string tableName)
    {
        // Try native: find table index by name, then get strings
        var nativeTables = _native?.GetStringTablesJson();
        if (!string.IsNullOrEmpty(nativeTables) && nativeTables.Length > 4 && nativeTables != "[]")
        {
            try
            {
                using var doc = JsonDocument.Parse(nativeTables);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString();
                    if (string.Equals(name, tableName, StringComparison.OrdinalIgnoreCase))
                    {
                        var id = item.GetProperty("id").GetInt32();
                        var nativeStr = _native?.GetTableStringsJson(id);
                        if (!string.IsNullOrEmpty(nativeStr) && nativeStr.Length > 4)
                        {
                            var result = new List<StringEntryInfo>();
                            using var strDoc = JsonDocument.Parse(nativeStr);
                            int idx = 0;
                            foreach (var s in strDoc.RootElement.EnumerateArray())
                                result.Add(new StringEntryInfo { Index = idx++, Value = s.GetString() ?? "" });
                            return result;
                        }
                    }
                }
            }
            catch { }
        }

        // Fallback: SwiftlyS2 API
        var fallback = new List<StringEntryInfo>();
        try
        {
            var table = _core.StringTable.FindTable(tableName);
            if (table == null) return fallback;
            for (int i = 0; i < table.NumStrings; i++)
            {
                try
                {
                    if (!table.IsStringIndexValid(i)) continue;
                    var str = table.GetString(i);
                    if (str != null)
                        fallback.Add(new StringEntryInfo { Index = i, Value = str });
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting strings for table {TableName}", tableName);
        }
        return fallback;
    }
}
