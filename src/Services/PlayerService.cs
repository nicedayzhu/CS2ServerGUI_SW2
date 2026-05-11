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

        // Build address→index map for entity lookup
        var addrToIndex = new Dictionary<long, uint>();
        try
        {
            for (uint i = 0; i < 4096; i++)
            {
                var ent = _core.EntitySystem.GetEntityByIndex(i);
                if (ent != null && ent.IsValid)
                    addrToIndex[(long)ent.Address] = i;
            }
        }
        catch { }

        try
        {
            var snapshot = _core.PlayerManager.GetAllPlayers().ToArray();
            foreach (var player in snapshot)
            {
                if (player == null || !player.IsValid)
                    continue;

                var info = new PlayerInfo
                {
                    Slot = player.PlayerID,
                    UserId = player.UserID,
                    Name = player.Name ?? "<unnamed>",
                    SteamId64 = player.SteamID,
                    State = GetConnectionState(player),
                    EntityIndex = player.PlayerID + 1,
                    IsFakeClient = player.IsFakeClient,
                };

                // Get controller info
                try
                {
                    var ctrl = player.Controller;
                    if (ctrl is INativeHandle cHandle && cHandle.IsValid)
                    {
                        var cAddr = (long)cHandle.Address;
                        info.ControllerPtr = $"0x{cAddr:X}";
                        addrToIndex.TryGetValue(cAddr, out var cIdx);
                        info.ControllerIndex = cIdx;
                    }
                }
                catch { }

                // Get pawn info
                try
                {
                    var pawn = player.PlayerPawn;
                    if (pawn is INativeHandle pHandle && pHandle.IsValid)
                    {
                        var pAddr = (long)pHandle.Address;
                        info.PawnPtr = $"0x{pAddr:X}";
                        addrToIndex.TryGetValue(pAddr, out var pIdx);
                        info.PawnIndex = pIdx;
                    }
                }
                catch { }

                result.Add(info);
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
