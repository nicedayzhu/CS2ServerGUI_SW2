using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public class UnlockService
{
    private readonly NativeCore? _native;
    private readonly ILogger _logger;

    public UnlockService(ISwiftlyCore core, NativeCore? native = null)
    {
        _native = native;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.UnlockService");
    }

    public UnlockResult UnlockAllCommands()
    {
        try
        {
            if (_native != null)
            {
                var unlocked = _native.UnlockAllConVars();
                return new UnlockResult { Success = unlocked > 0, CommandsUnlocked = unlocked, ConvarsUnlocked = unlocked, Message = $"Unlocked {unlocked} via native" };
            }
        }
        catch { }
        return new UnlockResult { Success = false, Message = "Native not available" };
    }

    public UnlockResult UnlockAllConVars() => UnlockAllCommands();
}
