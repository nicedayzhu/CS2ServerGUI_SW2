using System.Reflection;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class EntityBrowserService
{
    private readonly ISwiftlyCore _core;
    private readonly NativeCore? _native;
    private readonly ILogger _logger;
    private List<EntityClassInfo>? _entityClasses;

    public EntityBrowserService(ISwiftlyCore core, NativeCore? native = null)
    {
        _core = core;
        _native = native;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.EntityBrowser");
    }

    private Dictionary<long, uint>? _addrToIndex;
    private DateTime _addrCacheTime;

    private Dictionary<long, uint> GetEntityIndexMap()
    {
        if (_addrToIndex != null && (DateTime.UtcNow - _addrCacheTime).TotalSeconds < 5)
            return _addrToIndex;

        var map = new Dictionary<long, uint>();
        try
        {
            for (uint i = 0; i < 4096; i++)
            {
                var entity = _core.EntitySystem.GetEntityByIndex(i);
                if (entity != null && entity.IsValid)
                    map[(long)entity.Address] = i;
            }
        }
        catch { }
        _addrToIndex = map;
        _addrCacheTime = DateTime.UtcNow;
        return map;
    }

    public List<EntityInfo> GetAllEntities()
    {
        var result = new List<EntityInfo>();
        try
        {
            var addrToIndex = GetEntityIndexMap();
            var snapshot = _core.EntitySystem.GetAllEntities().ToArray();
            foreach (var entity in snapshot)
            {
                if (!entity.IsValid) continue;
                var vtableName = GetClassName(entity);
                string? dn = null;
                try
                {
                    var identity = entity.Entity;
                    if (identity != null)
                    {
                        var dp = identity.GetType().GetProperty("DesignerName");
                        if (dp != null) dn = dp.GetValue(identity) as string;
                    }
                }
                catch { }
                var addr = (long)entity.Address;
                addrToIndex.TryGetValue(addr, out var entityIndex);
                result.Add(new EntityInfo
                {
                    Index = entityIndex,
                    Serial = 0,
                    Handle = $"0x{addr:X}",
                    ClassName = vtableName,
                    DesignerName = !string.IsNullOrEmpty(dn) ? dn : vtableName,
                    EntityPtr = $"0x{addr:X}"
                });
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error enumerating entities"); }
        return result;
    }

    public List<SchemaFieldInfo> GetEntityFields(uint listIndex)
    {
        // Look up entity by entity system index
        try
        {
            var entity = _core.EntitySystem.GetEntityByIndex(listIndex);
            if (entity != null && entity.IsValid)
            {
                var ptr = $"0x{(long)entity.Address:X}";
                return GetEntityFieldsByPtr(ptr);
            }
        }
        catch { }
        return new List<SchemaFieldInfo>();
    }

    public List<SchemaFieldInfo> GetEntityFieldsByPtr(string ptrStr)
    {
        var result = new List<SchemaFieldInfo>();
        try
        {
            if (long.TryParse(ptrStr.Replace("0x", "").Replace("0X", ""),
                System.Globalization.NumberStyles.HexNumber, null, out var targetAddr) && targetAddr != 0)
            {
                // Try native schema walker first
                try
                {
                    // Get vtable/class name for schema lookup
                    string? className = null;
                    try
                    {
                        var snapshot = _core.EntitySystem.GetAllEntities().ToArray();
                        foreach (var e in snapshot)
                        {
                            if (!e.IsValid || (long)e.Address != targetAddr) continue;
                            className = _core.Memory.GetObjectPtrVtableName(e.Address);
                            break;
                        }
                    }
                    catch { }

                    var nativeJson = _native?.GetEntitySchemaJson((IntPtr)targetAddr, className);
                    _logger.LogWarning("Native schema ptr=0x{Ptr:X} class={Class} jsonLen={Len} prefix={Prefix}",
                        targetAddr, className ?? "(null)", nativeJson?.Length ?? -1,
                        nativeJson?.Length > 0 ? nativeJson[..Math.Min(80, nativeJson.Length)] : "(empty)");
                    if (!string.IsNullOrEmpty(nativeJson) && nativeJson.Length > 4 && nativeJson != "[]")
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(nativeJson);
                        ParseSchemaArray(doc.RootElement, result);
                        if (result.Count > 0)
                        {
                            _logger.LogDebug("Native schema returned {Count} fields", result.Count);
                            return result;
                        }
                    }
                    _logger.LogWarning("Native schema fallback, nativeJson len={Len}", nativeJson?.Length ?? -1);
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Native schema walker failed"); }
            }
        }
        catch { }

        // Fallback: C# reflection-based field reading
        return GetEntityFieldsByPtrLegacy(ptrStr);
    }

    private static void ParseSchemaArray(System.Text.Json.JsonElement el, List<SchemaFieldInfo> result)
    {
        foreach (var field in el.EnumerateArray())
        {
            var info = new SchemaFieldInfo
            {
                Name = field.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Type = field.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "",
                Offset = field.TryGetProperty("offset", out var o) ? o.GetInt32() : 0,
                Value = field.TryGetProperty("value", out var v) ? v.GetString() ?? "" : "",
            };
            if (field.TryGetProperty("children", out var children) && children.GetArrayLength() > 0)
            {
                var kids = new List<SchemaFieldInfo>();
                ParseSchemaArray(children, kids);
                info.Children = kids;
            }
            result.Add(info);
        }
    }

    private List<SchemaFieldInfo> GetEntityFieldsByPtrLegacy(string ptrStr)
    {
        var result = new List<SchemaFieldInfo>();
        try
        {
            long targetAddr = 0;
            if (long.TryParse(ptrStr.Replace("0x", "").Replace("0X", ""), System.Globalization.NumberStyles.HexNumber, null, out var addr))
                targetAddr = addr;
            var snapshot = _core.EntitySystem.GetAllEntities().ToArray();
            foreach (var entity in snapshot)
            {
                if (!entity.IsValid) continue;
                if (targetAddr != 0 && (long)entity.Address != targetAddr) continue;
                result.AddRange(GetFieldsFromEntity(entity, entity.Address, 0));
                break;
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error getting entity fields"); }
        return result;
    }

    private string GetClassName(SwiftlyS2.Shared.SchemaDefinitions.CEntityInstance entity)
    {
        try { var name = _core.Memory.GetObjectPtrVtableName(entity.Address); if (!string.IsNullOrEmpty(name)) return name; }
        catch { }
        return entity.GetType().Name;
    }

    private List<SchemaFieldInfo> GetFieldsFromEntity(object entity, IntPtr baseAddress, int depth)
    {
        if (depth > 3) return new();
        var result = new List<SchemaFieldInfo>();
        try
        {
            // Build offset map from Impl static fields
            var offsetMap = new Dictionary<string, int>();
            try
            {
                foreach (var f in entity.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (!f.Name.EndsWith("Offset")) continue;
                    var val = f.GetValue(null) as nint?;
                    if (val.HasValue)
                        offsetMap[f.Name.Replace("_", "").Replace("Offset", "")] = (int)val.Value;
                }
            }
            catch { }

            var entityType = entity.GetType();
            if (entityType.Name.EndsWith("Impl")) entityType = entityType.GetInterfaces().FirstOrDefault(i => !i.Name.EndsWith("Impl") && !i.Name.StartsWith("I")) ?? entityType;
            var skipNames = new HashSet<string> { "Address", "IsValid", "Item", "Entity", "EntityInstance", "EntityHandle",
                "Prev", "Next", "PrevByClass", "IsFakeClient" };
            var props = entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var prop in props)
            {
                if (skipNames.Contains(prop.Name) || prop.GetIndexParameters().Length > 0) continue;
                try
                {
                    var value = prop.GetValue(entity);
                    var typeName = SimplifyType(prop.PropertyType);
                    var valueStr = FormatValue(value);
                    int offset = offsetMap.TryGetValue(prop.Name, out var o) ? o : EstimateOffset(entity, prop);
                    bool networked = entityType.GetMethod(prop.Name + "Updated") != null;
                    var field = new SchemaFieldInfo { Name = prop.Name, Type = typeName, Value = valueStr, Offset = offset, IsNetworked = networked };
                    if (value != null && depth < 3 && !IsLeafType(prop.PropertyType))
                    {
                        if (value is SwiftlyS2.Shared.Natives.INativeHandle handle && handle.IsValid && handle.Address != IntPtr.Zero)
                            try { field.Children = GetFieldsFromObject(value, depth + 1); } catch { }
                        else try { field.Children = GetFieldsFromObject(value, depth + 1); } catch { }
                    }
                    result.Add(field);
                }
                catch { }
            }
        }
        catch { }
        return result;
    }

    private List<SchemaFieldInfo> GetFieldsFromObject(object obj, int depth)
    {
        var result = new List<SchemaFieldInfo>();
        if (obj is not SwiftlyS2.Shared.Natives.INativeHandle) return result;
        try
        {
            foreach (var prop in obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Take(30))
            {
                if (prop.Name is "Address" or "IsValid" || prop.GetIndexParameters().Length > 0) continue;
                try { var v = prop.GetValue(obj); if (v != null) result.Add(new SchemaFieldInfo { Name = prop.Name, Type = SimplifyType(prop.PropertyType), Value = FormatValue(v), Offset = 0 }); } catch { }
            }
        }
        catch { }
        return result;
    }

    private static int EstimateOffset(object entity, PropertyInfo prop)
    {
        try
        {
            var props = entity.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0).ToList();
            int idx = props.IndexOf(prop), offset = 0;
            for (int i = 0; i < idx; i++) { var t = props[i].PropertyType; offset += t.IsValueType ? (t == typeof(bool) || t == typeof(byte) ? 1 : t == typeof(short) || t == typeof(ushort) ? 2 : t == typeof(int) || t == typeof(uint) || t == typeof(float) ? 4 : 8) : 8; }
            return offset;
        }
        catch { return 0; }
    }

    public List<EntityClassInfo> GetEntityClasses()
    {
        if (_entityClasses != null) return _entityClasses;
        _entityClasses = new();
        try
        {
            var seen = new HashSet<string>();
            var snapshot = _core.EntitySystem.GetAllEntities().ToArray();
            foreach (var entity in snapshot)
            {
                if (!entity.IsValid) continue;
                var name = GetClassName(entity);
                if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
                _entityClasses.Add(new EntityClassInfo { ClassName = name, DesignerName = name });
            }
            _entityClasses.Sort((a, b) => string.CompareOrdinal(a.ClassName, b.ClassName));
        }
        catch { }
        return _entityClasses;
    }

    public ServerStatus GetServerStatus()
    {
        var s = new ServerStatus();
        try { var g = _core.Engine.GlobalVars; s.TickCount = g.TickCount; s.MaxClients = g.MaxClients; s.ServerIP = _core.Engine.ServerIP?.ToString() ?? ""; s.PlayerCount = _core.PlayerManager.PlayerCount; s.MapName = ""; }
        catch { }
        return s;
    }

    private static string SimplifyType(Type t) => t.IsGenericType ? $"{t.Name[..t.Name.IndexOf('`')]}<...>" : t.Name switch { "Int32" => "int", "Int64" => "long", "UInt32" => "uint", "UInt64" => "ulong", "Single" => "float", "Double" => "double", "Boolean" => "bool", "String" => "string", "IntPtr" => "ptr", _ => t.Name };
    private static bool IsLeafType(Type t) => t.IsPrimitive || t == typeof(string) || t == typeof(decimal) || t == typeof(IntPtr);
    private static string FormatValue(object? v) => v switch { null => "null", string s => s, IntPtr p => $"0x{(long)p:X}", long l => l.ToString(), int i => i.ToString(), uint u => u.ToString(), float f => f.ToString("F4"), double d => d.ToString("F4"), bool b => b ? "true" : "false", _ => v.ToString()?.Length > 128 ? v.ToString()?[..128] + "..." : v.ToString() ?? "?" };
}
