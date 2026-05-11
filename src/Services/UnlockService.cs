using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class UnlockService
{
    private readonly ISwiftlyCore _core;

    public UnlockService(ISwiftlyCore core)
    {
        _core = core;
    }

    public UnlockResult UnlockAllCommands()
    {
        var unlocked = _core.ConVar.UnlockAllCommands();
        return new UnlockResult
        {
            Success = unlocked > 0,
            CommandsUnlocked = unlocked,
            ConvarsUnlocked = 0,
            Message = $"Unlocked {unlocked} commands"
        };
    }

    public UnlockResult UnlockAllConVars()
    {
        var unlocked = _core.ConVar.UnlockAllConVars();
        return new UnlockResult
        {
            Success = unlocked > 0,
            CommandsUnlocked = 0,
            ConvarsUnlocked = unlocked,
            Message = $"Unlocked {unlocked} convars"
        };
    }
}
