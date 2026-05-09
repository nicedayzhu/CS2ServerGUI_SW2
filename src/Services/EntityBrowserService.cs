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
            uint index = 0;
            foreach (var entity in entities)
            {
                if (!entity.IsValid)
                    continue;

                var identity = entity.Entity;
                var designerName = identity?.DesignerName ?? entity.GetType().Name;

                result.Add(new EntityInfo
                {
                    Index = index,
                    Serial = 0,
                    Handle = $"0x{entity.Address:X}",
                    ClassName = designerName,
                    DesignerName = designerName,
                    EntityPtr = $"0x{entity.Address:X}"
                });

                index++;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error enumerating entities");
        }

        return result;
    }

    public List<SchemaFieldInfo> GetEntityFields(uint entityIndex)
    {
        var result = new List<SchemaFieldInfo>();

        try
        {
            var entity = _core.EntitySystem.GetEntityByIndex(entityIndex);
            if (entity == null)
                return result;

            result = GetFieldsFromEntity(entity);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting fields for entity {Index}", entityIndex);
        }

        return result;
    }

    public List<SchemaFieldInfo> GetEntityFieldsByAddress(string addressStr)
    {
        var result = new List<SchemaFieldInfo>();

        try
        {
            if (nint.TryParse(addressStr.Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, null, out var address))
            {
                var entity = _core.EntitySystem.GetEntityByAddress(address);
                if (entity != null)
                    result = GetFieldsFromEntity(entity);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting fields for entity at {Address}", addressStr);
        }

        return result;
    }

    private static List<SchemaFieldInfo> GetFieldsFromEntity(SwiftlyS2.Shared.SchemaDefinitions.CEntityInstance entity)
    {
        var fields = new List<SchemaFieldInfo>();

        try
        {
            var entityType = entity.GetType();
            var properties = entityType.GetProperties();

            foreach (var prop in properties)
            {
                try
                {
                    if (prop.Name is "Address" or "IsValid")
                        continue;

                    if (prop.GetIndexParameters().Length > 0)
                        continue;

                    if (prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition().Name.Contains("ISchemaClass"))
                        continue;

                    var value = prop.GetValue(entity);
                    var typeName = GetFriendlyTypeName(prop.PropertyType);

                    fields.Add(new SchemaFieldInfo
                    {
                        Name = prop.Name,
                        Type = typeName,
                        Value = FormatValue(value),
                        Offset = 0,
                        IsNetworked = false
                    });

                    if (value != null && !IsPrimitive(value.GetType()) && value is SwiftlyS2.Shared.Natives.INativeHandle handle && handle.IsValid)
                    {
                        var childFields = GetFieldsFromObject(value);
                        if (childFields != null && childFields.Count > 0)
                        {
                            fields[^1].Children = childFields;
                        }
                    }
                }
                catch
                {
                    // Skip inaccessible properties
                }
            }
        }
        catch
        {
        }

        return fields;
    }

    private static List<SchemaFieldInfo> GetFieldsFromObject(object obj)
    {
        var fields = new List<SchemaFieldInfo>();

        try
        {
            var type = obj.GetType();
            var properties = type.GetProperties();

            foreach (var prop in properties.Take(20))
            {
                try
                {
                    if (prop.Name is "Address" or "IsValid")
                        continue;

                    if (prop.GetIndexParameters().Length > 0)
                        continue;

                    if (prop.PropertyType.IsGenericType)
                        continue;

                    var value = prop.GetValue(obj);
                    if (value == null) continue;

                    var typeName = GetFriendlyTypeName(prop.PropertyType);

                    fields.Add(new SchemaFieldInfo
                    {
                        Name = prop.Name,
                        Type = typeName,
                        Value = FormatValue(value),
                        Offset = 0,
                        IsNetworked = false
                    });
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return fields;
    }

    public List<EntityClassInfo> GetEntityClasses()
    {
        if (_entityClasses != null)
            return _entityClasses;

        _entityClasses = new List<EntityClassInfo>();

        try
        {
            var entities = _core.EntitySystem.GetAllEntities();
            var seenClasses = new HashSet<string>();

            foreach (var entity in entities)
            {
                if (!entity.IsValid)
                    continue;

                var className = entity.Entity?.DesignerName ?? entity.GetType().Name;
                if (string.IsNullOrEmpty(className))
                    continue;

                if (seenClasses.Add(className))
                {
                    _entityClasses.Add(new EntityClassInfo
                    {
                        ClassName = className,
                        DesignerName = className
                    });
                }
            }

            _entityClasses.Sort((a, b) => string.CompareOrdinal(a.ClassName, b.ClassName));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting entity classes");
        }

        return _entityClasses;
    }

    public ServerStatus GetServerStatus()
    {
        var status = new ServerStatus();

        try
        {
            var globals = _core.Engine.GlobalVars;
            status.TickCount = globals.TickCount;
            status.MaxClients = globals.MaxClients;
            status.ServerIP = _core.Engine.ServerIP?.ToString() ?? "N/A";
            status.PlayerCount = _core.PlayerManager.PlayerCount;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting server status");
        }

        return status;
    }

    private static string GetFriendlyTypeName(Type type)
    {
        if (type.IsGenericType)
        {
            var name = type.Name[..type.Name.IndexOf('`')];
            var args = string.Join(", ", type.GetGenericArguments().Select(GetFriendlyTypeName));
            return $"{name}<{args}>";
        }

        return type.Name switch
        {
            "Int32" => "int",
            "Int64" => "long",
            "UInt32" => "uint",
            "UInt64" => "ulong",
            "Single" => "float",
            "Double" => "double",
            "Boolean" => "bool",
            "String" => "string",
            "IntPtr" => "pointer",
            "UIntPtr" => "pointer",
            _ => type.Name
        };
    }

    private static bool IsPrimitive(Type type)
    {
        return type.IsPrimitive || type == typeof(string) || type == typeof(decimal) || type == typeof(IntPtr) || type == typeof(UIntPtr);
    }

    private static string FormatValue(object? value)
    {
        if (value == null) return "null";
        if (value is string s) return s;
        if (value is IntPtr ptr) return $"0x{ptr:X}";
        if (value is nint n) return $"0x{n:X}";
        if (value is float f) return f.ToString("F6");
        if (value is double d) return d.ToString("F6");
        if (value is bool b) return b ? "true" : "false";
        return value.ToString() ?? "?";
    }
}
