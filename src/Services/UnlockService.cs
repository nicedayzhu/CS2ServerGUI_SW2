using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class UnlockService
{
    private readonly NativeCore _native;

    public UnlockService(NativeCore native)
    {
        _native = native;
    }

    public UnlockResult UnlockAllCommands()
    {
        var count = _native.UnlockAllCommands();
        return new UnlockResult { Success = count > 0, CommandsUnlocked = count, Message = $"Unlocked {count} commands" };
    }

    public UnlockResult UnlockAllConVars()
    {
        var count = _native.UnlockAllConVars();
        return new UnlockResult { Success = count > 0, ConvarsUnlocked = count, Message = $"Unlocked {count} convars" };
    }
}
