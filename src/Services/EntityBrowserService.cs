using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class EntityBrowserService
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _logger;
    private readonly NativeCore _native;
    private List<EntityClassInfo>? _entityClasses;
    private Dictionary<string, List<SdkFieldDef>>? _sdkFields;  // all fields including inherited
    private Dictionary<string, HashSet<string>>? _sdkBases;       // direct parent classes

    private record SdkFieldDef(string Name, string Type, int Offset, bool Networked);

    public EntityBrowserService(ISwiftlyCore core, NativeCore native)
    {
        _core = core;
        _native = native;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.EntityBrowser");
        LoadSdkSchema(core.PluginPath);
    }

    private void LoadSdkSchema(string pluginDir)
    {
        _sdkFields = new(StringComparer.OrdinalIgnoreCase);
        _sdkBases = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var sdkPath = @"F:\csgoserver_win\cs2\game\csgo\addons\swiftlys2\gamedata\cs2\sdk.json";
            _logger.LogWarning("LoadSdkSchema: checking {Path}", sdkPath);
            if (!File.Exists(sdkPath)) { _logger.LogWarning("sdk.json not found at {Path}", sdkPath); return; }
            var text = File.ReadAllText(sdkPath);
            var json = System.Text.Json.JsonDocument.Parse(text);
            var root = json.RootElement;
            if (!root.TryGetProperty("classes", out var classes)) { _logger.LogWarning("no classes prop"); return; }

            // First pass: read raw fields and base classes
            var rawFields = new Dictionary<string, List<SdkFieldDef>>(StringComparer.OrdinalIgnoreCase);
            foreach (var cls in classes.EnumerateArray())
            {
                var name = cls.GetProperty("name").GetString();
                if (string.IsNullOrEmpty(name)) continue;
                var fields = new List<SdkFieldDef>();
                if (cls.TryGetProperty("fields", out var flds))
                {
                    foreach (var f in flds.EnumerateArray())
                    {
                        var fName = f.GetProperty("name").GetString() ?? "";
                        var fType = f.TryGetProperty("type", out var t) ? t.GetString() ?? "?" : "?";
                        var fOff = f.TryGetProperty("offset", out var o) ? o.GetInt32() : 0;
                        var fNet = f.TryGetProperty("networked", out var n) && n.GetBoolean();
                        fields.Add(new SdkFieldDef(fName, fType, fOff, fNet));
                    }
                }
                rawFields[name] = fields;
                var bases = new List<string>();
                if (cls.TryGetProperty("base_classes", out var bcs))
                    foreach (var b in bcs.EnumerateArray()) bases.Add(b.GetString() ?? "");
                _sdkBases[name] = new HashSet<string>(bases, StringComparer.OrdinalIgnoreCase);
            }

            // Second pass: merge fields from all ancestors
            foreach (var (name, _) in rawFields)
            {
                var merged = new List<SdkFieldDef>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                MergeAncestorFields(name, rawFields, merged, seen, 0);
                _sdkFields[name] = merged;
            }

            _logger.LogWarning("Loaded {Count} classes from sdk.json (with inheritance)", _sdkFields.Count);
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to load sdk.json"); }
    }

    private void MergeAncestorFields(string className, Dictionary<string, List<SdkFieldDef>> raw,
        List<SdkFieldDef> merged, HashSet<string> seen, int depth)
    {
        if (depth > 10 || !raw.TryGetValue(className, out var fields)) return;
        // Process bases first (parents before own fields)
        if (_sdkBases != null && _sdkBases.TryGetValue(className, out var bases))
            foreach (var b in bases) MergeAncestorFields(b, raw, merged, seen, depth + 1);
        // Add own fields
        foreach (var f in fields)
            if (seen.Add(f.Name)) merged.Add(f);
    }

    private List<SchemaFieldInfo> GetEntityFieldsByPtrLegacy(string ptrStr)
    {
        var result = new List<SchemaFieldInfo>();
        try
        {
            if (!long.TryParse(ptrStr.Replace("0x", "").Replace("0X", ""),
                System.Globalization.NumberStyles.HexNumber, null, out var targetAddr) || targetAddr == 0)
                return result;

            var className = _core.Memory.GetObjectPtrVtableName((nint)targetAddr);
            if (string.IsNullOrEmpty(className)) return result;

            // Read fields from sdk.json (flat fields)
            if (_sdkFields != null && _sdkFields.TryGetValue(className, out var sdkDefs))
            {
                foreach (var def in sdkDefs)
                {
                    try
                    {
                        var fieldPtr = (nint)(targetAddr + def.Offset);
                        var value = ReadFieldValue(fieldPtr, def.Type);
                        var info = new SchemaFieldInfo
                        {
                            Name = def.Name,
                            Type = def.Type,
                            Offset = def.Offset,
                            Value = value,
                            IsNetworked = def.Networked
                        };

                        // If this is a nested class type, try to walk it recursively
                        if (def.Type is not ("int32" or "uint32" or "int64" or "uint64"
                            or "int16" or "uint16" or "int8" or "uint8" or "char" or "byte"
                            or "bool" or "float32" or "float64" or "float" or "double"
                            or "Vector" or "QAngle" or "Color" or "CUtlString" or "string"
                            or "CHandle" or "CEntityHandle" or "ptr"))
                        {
                            var childClassName = def.Type;
                            if (_sdkFields.TryGetValue(childClassName, out var childDefs))
                            {
                                var children = new List<SchemaFieldInfo>();
                                foreach (var cd in childDefs.Take(50))
                                {
                                    try
                                    {
                                        var cptr = (nint)(fieldPtr + cd.Offset);
                                        children.Add(new SchemaFieldInfo
                                        {
                                            Name = cd.Name,
                                            Type = cd.Type,
                                            Offset = cd.Offset,
                                            Value = ReadFieldValue(cptr, cd.Type),
                                            IsNetworked = cd.Networked
                                        });
                                    }
                                    catch { }
                                }
                                if (children.Count > 0) info.Children = children;
                            }
                        }
                        result.Add(info);
                    }
                    catch { }
                }
            }

            // Also walk generated Impl properties if available
            if (result.Count == 0)
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "SwiftlyS2.CS2") continue;
                    var implType = asm.GetType($"SwiftlyS2.Generated.Schemas.Classes.{className}Impl");
                    if (implType == null) break;
                    var method = typeof(SwiftlyS2.Shared.Memory.IMemoryService)
                        .GetMethod("ToSchemaClass")!.MakeGenericMethod(implType);
                    var schemaObj = method.Invoke(_core.Memory, [(nint)targetAddr]);
                    if (schemaObj != null)
                        result.AddRange(WalkSchemaProperties(schemaObj, implType, (nint)targetAddr, 0));
                    break;
                }
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error reading entity fields"); }
        return result;
    }

    private static unsafe string ReadCharString(nint ptr)
    {
        if (ptr == IntPtr.Zero) return "";
        var span = new ReadOnlySpan<byte>((void*)ptr, 256);
        int len = span.IndexOf((byte)0);
        if (len < 0) len = 256;
        return System.Text.Encoding.UTF8.GetString(span[..len]);
    }

    private static unsafe string ReadFieldValue(nint ptr, string type)
    {
        if (ptr == IntPtr.Zero) return "null";
        return type switch
        {
            "char" => ReadCharString(ptr),
            "bool" => (*(byte*)ptr != 0).ToString().ToLower(),
            "int8" => (*(sbyte*)ptr).ToString(),
            "uint8" or "byte" => (*(byte*)ptr).ToString(),
            "int16" => (*(short*)ptr).ToString(),
            "uint16" => (*(ushort*)ptr).ToString(),
            "int32" or "int" => (*(int*)ptr).ToString(),
            "uint32" or "uint" => (*(uint*)ptr).ToString(),
            "int64" or "long" => (*(long*)ptr).ToString(),
            "uint64" or "ulong" => (*(ulong*)ptr).ToString(),
            "float" or "float32" => (*(float*)ptr).ToString("F4"),
            "double" or "float64" => (*(double*)ptr).ToString("F4"),
            "Vector" => $"{(*(float*)(ptr)):F2} {(*(float*)(ptr + 4)):F2} {(*(float*)(ptr + 8)):F2}",
            "QAngle" => $"{(*(float*)(ptr)):F2} {(*(float*)(ptr + 4)):F2} {(*(float*)(ptr + 8)):F2}",
            "Color" => $"{*(byte*)(ptr)} {*(byte*)(ptr + 1)} {*(byte*)(ptr + 2)} {*(byte*)(ptr + 3)}",
            "CUtlString" or "string" => Marshal.PtrToStringAnsi(*(nint*)ptr) ?? "",
            "CHandle" or "CEntityHandle" => $"0x{*(ulong*)ptr:X}",
            _ => $"0x{*(long*)ptr:X}"
        };
    }

    private List<SchemaFieldInfo> WalkSchemaProperties(object obj, Type type, nint baseAddr, int depth)
    {
        if (depth > 3 || obj == null) return new();
        var result = new List<SchemaFieldInfo>();
        // Read offset map from Impl static fields
        var offsetMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in type.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
        {
            if (!f.Name.EndsWith("Offset")) continue;
            var val = f.GetValue(null) as nint?;
            if (val.HasValue)
                offsetMap[f.Name.Replace("_", "").Replace("Offset", "")] = (int)val.Value;
        }

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.Name is "Address" or "Recipients" or "IsManuallyAllocated") continue;
            try
            {
                var value = prop.GetValue(obj);
                var info = new SchemaFieldInfo
                {
                    Name = prop.Name,
                    Type = prop.PropertyType.Name,
                    Offset = offsetMap.TryGetValue(prop.Name, out var off) ? off : 0,
                    Value = value?.ToString() ?? "null",
                    IsNetworked = type.GetMethod($"{prop.Name}Updated") != null
                };
                if (value != null && !value.GetType().IsPrimitive && value.GetType() != typeof(string)
                    && depth < 2 && value is not System.Collections.IEnumerable)
                {
                    info.Children = WalkSchemaProperties(value, value.GetType(), baseAddr, depth + 1);
                }
                result.Add(info);
            }
            catch { }
        }
        return result;
    }

    private string GetClassName(SwiftlyS2.Shared.SchemaDefinitions.CEntityInstance entity)
    {
        try { var name = _core.Memory.GetObjectPtrVtableName(entity.Address); if (!string.IsNullOrEmpty(name)) return name; }
        catch { }
        return entity.GetType().Name;
    }

    public List<EntityInfo> GetAllEntities()
    {
        var result = new List<EntityInfo>();
        try
        {
            var snapshot = _core.EntitySystem.GetAllEntities().ToArray();
            foreach (var entity in snapshot)
            {
                if (!entity.IsValid) continue;
                result.Add(new EntityInfo
                {
                    Index = entity.Index,
                    ClassName = GetClassName(entity),
                    DesignerName = entity.DesignerName ?? "",
                    EntityPtr = $"0x{(long)entity.Address:X}"
                });
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error enumerating entities"); }
        return result;
    }

    public List<SchemaFieldInfo> GetEntityFields(uint listIndex)
    {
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
            if (!long.TryParse(ptrStr.Replace("0x", "").Replace("0X", ""),
                System.Globalization.NumberStyles.HexNumber, null, out var targetAddr) || targetAddr == 0)
                return result;

            var className = _core.Memory.GetObjectPtrVtableName((nint)targetAddr);
            _logger.LogWarning("GetFieldsByPtr: class={Class} inSdk={InSdk}", className ?? "(null)", className != null && _sdkFields != null && _sdkFields.ContainsKey(className));
            if (string.IsNullOrEmpty(className)) return result;

            // Read fields from sdk.json (with inherited fields)
            if (_sdkFields != null && _sdkFields.TryGetValue(className, out var sdkDefs))
            {
                foreach (var def in sdkDefs)
                {
                    try
                    {
                        var fieldPtr = (nint)(targetAddr + def.Offset);
                        var value = ReadFieldValue(fieldPtr, def.Type);
                        var info = new SchemaFieldInfo
                        {
                            Name = def.Name,
                            Type = def.Type,
                            Offset = def.Offset,
                            Value = value,
                            IsNetworked = def.Networked
                        };

                        // Nest if type is a known class
                        if (def.Type is not ("int32" or "uint32" or "int64" or "uint64"
                            or "int16" or "uint16" or "int8" or "uint8" or "char" or "byte"
                            or "bool" or "float32" or "float64" or "float" or "double"
                            or "Vector" or "QAngle" or "Color" or "CUtlString" or "string"
                            or "CHandle" or "CEntityHandle" or "ptr"))
                        {
                            if (_sdkFields.TryGetValue(def.Type, out var childDefs))
                            {
                                var children = new List<SchemaFieldInfo>();
                                foreach (var cd in childDefs.Take(50))
                                {
                                    try
                                    {
                                        var cptr = (nint)(fieldPtr + cd.Offset);
                                        children.Add(new SchemaFieldInfo
                                        {
                                            Name = cd.Name, Type = cd.Type, Offset = cd.Offset,
                                            Value = ReadFieldValue(cptr, cd.Type), IsNetworked = cd.Networked
                                        });
                                    }
                                    catch { }
                                }
                                if (children.Count > 0) info.Children = children;
                            }
                        }
                        result.Add(info);
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Error reading entity fields"); }
        return result;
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
