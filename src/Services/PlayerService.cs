using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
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
                    EntityIndex = (int?)player.Controller?.Entity?.NameStringTableIndex ?? -1,
                    IsFakeClient = player.IsFakeClient,
                    ControllerPtr = player.Controller?.Entity != null
                        ? $"0x{(long)player.Controller.Entity.Address:X}"
                        : ""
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
}
