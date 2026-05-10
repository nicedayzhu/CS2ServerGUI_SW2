using System.Reflection;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class EntityBrowserService
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _logger;
    private List<EntityClassInfo>? _entityClasses;

    public EntityBrowserService(ISwiftlyCore core)
    {
        _core = core;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.EntityBrowser");
    }

    public List<EntityInfo> GetAllEntities()
    {
        var result = new List<EntityInfo>();
        try
        {
            var entities = _core.EntitySystem.GetAllEntities();
            uint idx = 0;
            foreach (var entity in entities)
            {
                if (!entity.IsValid) continue;
                var vtableName = GetClassName(entity);
                var designerName = GetDesignerName(entity);
                var addr = (long)entity.Address;
                result.Add(new EntityInfo { Index = idx++, Serial = 0, Handle = $"0x{addr:X}", ClassName = vtableName, DesignerName = designerName, EntityPtr = $"0x{addr:X}" });
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error enumerating entities"); }
        return result;
    }

    public List<SchemaFieldInfo> GetEntityFields(uint listIndex)
    {
        var result = new List<SchemaFieldInfo>();
        try
        {
            // Use list index to find the entity by iterating again
            var entities = _core.EntitySystem.GetAllEntities();
            uint idx = 0;
            foreach (var entity in entities)
            {
                if (!entity.IsValid) continue;
                if (idx++ == listIndex)
                {
                    result.AddRange(GetFieldsFromEntity(entity, entity.Address, 0));
                    break;
                }
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error getting entity fields"); }
        return result;
    }

    private string GetClassName(SwiftlyS2.Shared.SchemaDefinitions.CEntityInstance entity)
    {
        try
        {
            var name = _core.Memory.GetObjectPtrVtableName(entity.Address);
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch { }
        return entity.GetType().Name;
    }

    private string GetDesignerName(SwiftlyS2.Shared.SchemaDefinitions.CEntityInstance entity)
    {
        try
        {
            var ident = entity.Entity;
            if (ident != null && !string.IsNullOrEmpty(ident.DesignerName))
                return ident.DesignerName;
        }
        catch { }
        return GetClassName(entity);
    }

    private List<SchemaFieldInfo> GetFieldsFromEntity(object entity, IntPtr baseAddress, int depth)
    {
        if (depth > 3) return new(); // Limit recursion depth
        var result = new List<SchemaFieldInfo>();
        try
        {
            var entityType = entity.GetType();
            if (entityType.Name.EndsWith("Impl")) entityType = entityType.GetInterfaces().FirstOrDefault(i => !i.Name.EndsWith("Impl") && !i.Name.StartsWith("I")) ?? entityType;

            var props = entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var prop in props)
            {
                if (prop.Name is "Address" or "IsValid" or "Item" || prop.GetIndexParameters().Length > 0) continue;

                SchemaFieldInfo? field = null;
                try
                {
                    var value = prop.GetValue(entity);
                    var typeName = SimplifyType(prop.PropertyType);
                    var valueStr = FormatValue(value);
                    int offset = EstimateOffset(entity, prop);

                    field = new SchemaFieldInfo { Name = prop.Name, Type = typeName, Value = valueStr, Offset = offset, IsNetworked = false };

                    // Drill into nested schema objects
                    if (value != null && depth < 3 && !IsLeafType(prop.PropertyType))
                    {
                        if (value is SwiftlyS2.Shared.Natives.INativeHandle handle && handle.IsValid && handle.Address != IntPtr.Zero)
                        {
                            try { field.Children = GetFieldsFromObject(value, depth + 1); } catch { }
                        }
                        else
                        {
                            try { field.Children = GetFieldsFromObject(value, depth + 1); } catch { }
                        }
                    }
                }
                catch { continue; }
                if (field != null) result.Add(field);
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
                try
                {
                    var value = prop.GetValue(obj);
                    if (value == null) continue;
                    result.Add(new SchemaFieldInfo { Name = prop.Name, Type = SimplifyType(prop.PropertyType), Value = FormatValue(value), Offset = 0, IsNetworked = false });
                }
                catch { }
            }
        }
        catch { }
        return result;
    }

    private static int EstimateOffset(object entity, System.Reflection.PropertyInfo prop)
    {
        // Rough estimate based on field order and type sizes
        try
        {
            var props = entity.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0).ToList();
            int idx = props.IndexOf(prop);
            int offset = 0;
            for (int i = 0; i < idx && i < props.Count; i++)
            {
                var t = props[i].PropertyType;
                if (t.IsValueType) offset += t == typeof(bool) || t == typeof(byte) ? 1 : t == typeof(short) || t == typeof(ushort) ? 2 : t == typeof(int) || t == typeof(uint) || t == typeof(float) ? 4 : 8;
                else offset += 8; // reference type = pointer
            }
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
            foreach (var entity in _core.EntitySystem.GetAllEntities())
            {
                if (!entity.IsValid) continue;
                var name = GetClassName(entity);
                if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
                _entityClasses.Add(new EntityClassInfo { ClassName = name, DesignerName = name });
            }
            _entityClasses.Sort((a, b) => string.CompareOrdinal(a.ClassName, b.ClassName));
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error getting entity classes"); }
        return _entityClasses;
    }

    public ServerStatus GetServerStatus()
    {
        var status = new ServerStatus();
        try
        {
            var g = _core.Engine.GlobalVars;
            status.TickCount = g.TickCount;
            status.MaxClients = g.MaxClients;
            status.ServerIP = _core.Engine.ServerIP?.ToString() ?? "";
            status.PlayerCount = _core.PlayerManager.PlayerCount;
        }
        catch { }
        return status;
    }

    private static string SimplifyType(Type t)
    {
        if (t.IsGenericType) return $"{t.Name[..t.Name.IndexOf('`')]}<{string.Join(",", t.GetGenericArguments().Select(SimplifyType))}>";
        return t.Name switch { "Int32" => "int", "Int64" => "long", "UInt32" => "uint", "UInt64" => "ulong", "Single" => "float", "Double" => "double", "Boolean" => "bool", "String" => "string", "IntPtr" => "ptr", _ => t.Name };
    }

    private static bool IsLeafType(Type t) => t.IsPrimitive || t == typeof(string) || t == typeof(decimal) || t == typeof(IntPtr);

    private static string FormatValue(object? value) => value switch
    {
        null => "null", string s => s, IntPtr p => $"0x{(long)p:X}", long l => l.ToString(), int i => i.ToString(), uint u => u.ToString(), float f => f.ToString("F4"), double d => d.ToString("F4"), bool b => b ? "true" : "false",
        _ => value.ToString()?.Truncate(128) ?? "?"
    };
}

public static class StringExt { public static string Truncate(this string s, int len) => s.Length <= len ? s : s[..len] + "..."; }
