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

        try
        {
            foreach (var tableName in CommonStringTables)
            {
                try
                {
                    var table = _core.StringTable.FindTable(tableName);
                    if (table == null)
                        continue;

                    result.Add(new StringTableInfo
                    {
                        Id = table.TableId,
                        Name = table.TableName,
                        NumStrings = table.NumStrings
                    });
                }
                catch
                {
                }
            }

            result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error enumerating string tables");
        }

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
