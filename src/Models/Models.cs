using System.Text.Json.Serialization;

namespace CS2ServerGUI.Models;

public sealed class EntityInfo
{
    [JsonPropertyName("index")]
    public uint Index { get; set; }

    [JsonPropertyName("serial")]
    public uint Serial { get; set; }

    [JsonPropertyName("handle")]
    public string Handle { get; set; } = "";

    [JsonPropertyName("className")]
    public string ClassName { get; set; } = "";

    [JsonPropertyName("designerName")]
    public string DesignerName { get; set; } = "";

    [JsonPropertyName("entityPtr")]
    public string EntityPtr { get; set; } = "";
}

public sealed class SchemaFieldInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";

    [JsonPropertyName("offset")]
    public int Offset { get; set; }

    [JsonPropertyName("children")]
    public List<SchemaFieldInfo>? Children { get; set; }

    [JsonPropertyName("isNetworked")]
    public bool IsNetworked { get; set; }
}

public sealed class PlayerInfo
{
    [JsonPropertyName("slot")]
    public int Slot { get; set; }

    [JsonPropertyName("userId")]
    public int UserId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("steamId64")]
    public ulong SteamId64 { get; set; }

    [JsonPropertyName("state")]
    public string State { get; set; } = "";

    [JsonPropertyName("entityIndex")]
    public int EntityIndex { get; set; }

    [JsonPropertyName("isFakeClient")]
    public bool IsFakeClient { get; set; }

    [JsonPropertyName("controllerPtr")]
    public string ControllerPtr { get; set; } = "";

    [JsonPropertyName("controllerIndex")]
    public uint ControllerIndex { get; set; }

    [JsonPropertyName("pawnPtr")]
    public string PawnPtr { get; set; } = "";

    [JsonPropertyName("pawnIndex")]
    public uint PawnIndex { get; set; }
}

public sealed class StringTableInfo
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("numStrings")]
    public int NumStrings { get; set; }

    [JsonPropertyName("strings")]
    public List<StringEntryInfo>? Strings { get; set; }
}

public sealed class StringEntryInfo
{
    [JsonPropertyName("index")]
    public int Index { get; set; }

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";
}

public sealed class ConVarInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("defaultValue")]
    public string DefaultValue { get; set; } = "";

    [JsonPropertyName("flags")]
    public string Flags { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";
}

public sealed class ConCommandInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("flags")]
    public string Flags { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";
}

public sealed class NetMessageEvent
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("messageId")]
    public int MessageId { get; set; }

    [JsonPropertyName("direction")]
    public string Direction { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("data")]
    public string Data { get; set; } = "";

    [JsonPropertyName("senderName")]
    public string SenderName { get; set; } = "";

    [JsonPropertyName("playerId")]
    public int PlayerId { get; set; }

    [JsonPropertyName("timestamp")]
    public string Timestamp { get; set; } = "";

    [JsonPropertyName("size")]
    public int Size { get; set; }
}

public sealed class EntityClassInfo
{
    [JsonPropertyName("className")]
    public string ClassName { get; set; } = "";

    [JsonPropertyName("designerName")]
    public string DesignerName { get; set; } = "";
}

public sealed class UnlockResult
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("commandsUnlocked")]
    public int CommandsUnlocked { get; set; }

    [JsonPropertyName("convarsUnlocked")]
    public int ConvarsUnlocked { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}

public sealed class ServerStatus
{
    [JsonPropertyName("mapName")]
    public string MapName { get; set; } = "";

    [JsonPropertyName("tickCount")]
    public int TickCount { get; set; }

    [JsonPropertyName("maxClients")]
    public int MaxClients { get; set; }

    [JsonPropertyName("playerCount")]
    public int PlayerCount { get; set; }

    [JsonPropertyName("serverIP")]
    public string ServerIP { get; set; } = "";

    [JsonPropertyName("isEventLogging")]
    public bool IsEventLogging { get; set; } = true;
}
