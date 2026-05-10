using System.Reflection;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.Natives;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class PlayerService
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _logger;

    public PlayerService(ISwiftlyCore core)
    {
        _core = core;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.PlayerService");
    }

    public List<PlayerInfo> GetAllPlayers()
    {
        var result = new List<PlayerInfo>();

        try
        {
            var snapshot = _core.PlayerManager.GetAllPlayers().ToArray();
            foreach (var player in snapshot)
            {
                if (player == null || !player.IsValid)
                    continue;

                result.Add(new PlayerInfo
                {
                    Slot = player.PlayerID,
                    UserId = player.UserID,
                    Name = player.Name ?? "<unnamed>",
                    SteamId64 = player.SteamID,
                    State = GetConnectionState(player),
                    // Entity index for player controllers is slot+1 in CS2 (slots are 0-based, entity indices 1-based)
                    EntityIndex = player.PlayerID + 1,
                    IsFakeClient = player.IsFakeClient,
                    ControllerPtr = GetControllerPtr(player)
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting player list");
        }

        return result;
    }

    private static string GetConnectionState(IPlayer player)
    {
        if (!player.IsValid)
            return "Invalid";
        if (player.IsFakeClient)
            return "Bot";
        if (player.IsAuthorized)
            return "Connected";
        return "Connecting";
    }

    private static string GetControllerPtr(IPlayer player)
    {
        try
        {
            // Try controller address directly (SwiftlyS2 native handle)
            if (player.Controller is INativeHandle ctrl && ctrl.IsValid && ctrl.Address != IntPtr.Zero)
                return $"0x{(long)ctrl.Address:X}";

            // Try via Entity wrapper
            try
            {
                var ent = player.Controller?.GetType().GetProperty("Entity")?.GetValue(player.Controller);
                if (ent is INativeHandle entHandle && entHandle.IsValid && entHandle.Address != IntPtr.Zero)
                    return $"0x{(long)entHandle.Address:X}";
            }
            catch { }

            // Last resort: try Address property directly
            try
            {
                var addr = player.Controller?.GetType().GetProperty("Address")?.GetValue(player.Controller) as IntPtr?;
                if (addr.HasValue && addr.Value != IntPtr.Zero)
                    return $"0x{(long)addr.Value:X}";
            }
            catch { }
        }
        catch { }
        return "";
    }
}
