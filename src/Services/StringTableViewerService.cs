using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class StringTableViewerService
{
    private readonly ISwiftlyCore _core;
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

    private readonly NativeCore? _native;

    public StringTableViewerService(ISwiftlyCore core, NativeCore? native = null)
    {
        _core = core;
        _native = native;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.StringTable");
    }

    public List<StringTableInfo> GetAllTables()
    {
        var result = new List<StringTableInfo>();
        var seen = new HashSet<string>();

        // Method 1: try known names first
        try
        {
            foreach (var name in CommonStringTables)
            {
                var table = _core.StringTable.FindTable(name);
                if (table != null && seen.Add(table.TableName))
                    result.Add(new StringTableInfo { Id = table.TableId, Name = table.TableName, NumStrings = table.NumStrings });
            }
        }
        catch { }

        // Method 2: try ID iteration (tables usually have contiguous IDs 0..N)
        try
        {
            for (int id = 0; id < 64; id++)
            {
                var table = _core.StringTable.FindTableById(id);
                if (table != null && seen.Add(table.TableName))
                    result.Add(new StringTableInfo { Id = table.TableId, Name = table.TableName, NumStrings = table.NumStrings });
            }
        }
        catch { }

        result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    public List<StringEntryInfo> GetTableStrings(string tableName)
    {
        var result = new List<StringEntryInfo>();

        try
        {
            var table = _core.StringTable.FindTable(tableName);
            if (table == null)
                return result;

            for (int i = 0; i < table.NumStrings; i++)
            {
                try
                {
                    if (!table.IsStringIndexValid(i))
                        continue;

                    var str = table.GetString(i);
                    if (str != null)
                    {
                        result.Add(new StringEntryInfo
                        {
                            Index = i,
                            Value = str
                        });
                    }
                }
                catch
                {
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting strings for table {TableName}", tableName);
        }

        return result;
    }
}
