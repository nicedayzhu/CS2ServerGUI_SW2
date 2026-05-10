using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

/// <summary>
/// Enumerates INetworkStringTable data via SwiftlyS2's Core.StringTable API.
/// This is the authoritative path — no native DLL vtable hacks.
///
/// Background: the old native EnumerateStringTables/GetTableStrings used raw vtable
/// index guesses (vt[10]/vt[11] for container, tv[3] for GetString which is actually
/// SetTick). Core.StringTable calls SwiftlyS2's own bindings which use the typed
/// C++ interface directly, so they are always correct.
/// </summary>
public class StringTableViewerService
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _logger;

    // MAX_TABLES is 32 per networkstringtabledefs.h, but iterate a bit beyond
    // to be safe since the engine can have up to 64 in practice.
    private const int MaxTableIdScan = 64;

    public StringTableViewerService(ISwiftlyCore core)
    {
        _core = core;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.StringTable");
    }

    /// <summary>
    /// Returns all string tables by scanning IDs 0..MaxTableIdScan-1.
    /// Core.StringTable.FindTableById returns null for invalid IDs.
    /// Results are sorted by name.
    /// </summary>
    public List<StringTableInfo> GetAllTables()
    {
        var result = new List<StringTableInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (int id = 0; id < MaxTableIdScan; id++)
            {
                var table = _core.StringTable.FindTableById(id);
                if (table == null) continue;

                var name = table.TableName;
                if (string.IsNullOrEmpty(name)) continue;
                if (!seen.Add(name)) continue;

                result.Add(new StringTableInfo
                {
                    Id = table.TableId,
                    Name = name,
                    NumStrings = table.NumStrings
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error enumerating string tables");
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    /// <summary>
    /// Returns all string entries in a named table.
    /// Uses Core.StringTable.FindTable for O(1) lookup by name.
    /// </summary>
    public List<StringEntryInfo> GetTableStrings(string tableName)
    {
        var result = new List<StringEntryInfo>();
        try
        {
            var table = _core.StringTable.FindTable(tableName);
            if (table == null)
            {
                _logger.LogDebug("StringTable '{Name}' not found", tableName);
                return result;
            }

            int count = table.NumStrings;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    if (!table.IsStringIndexValid(i)) continue;
                    var str = table.GetString(i);
                    if (str != null)
                        result.Add(new StringEntryInfo { Index = i, Value = str });
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error reading string index {Index} from table '{Name}'", i, tableName);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting strings for table '{TableName}'", tableName);
        }
        return result;
    }
}
