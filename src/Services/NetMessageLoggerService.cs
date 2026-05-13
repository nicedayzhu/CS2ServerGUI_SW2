using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;

namespace CS2ServerGUI.Services;

public sealed class NetMessageLoggerService : IDisposable
{
    private readonly ISwiftlyCore _core;
    private readonly ILogger _logger;
    private readonly ConcurrentQueue<NetMessageEvent> _events = new();
    private long _eventId;
    private int _maxEvents = 5000;
    private volatile bool _isPaused;

    public bool IsPaused => _isPaused;
    public int EventCount => _events.Count;

    public event Action<NetMessageEvent>? OnNewEvent;

    public NetMessageLoggerService(ISwiftlyCore core)
    {
        _core = core;
        _logger = core.LoggerFactory.CreateLogger("CS2ServerGUI.NetMessageLogger");
    }

    public void Pause() { _isPaused = true; }
    public void Resume() { _isPaused = false; }

    public void Clear()
    {
        while (_events.TryDequeue(out _)) { }
        // Use Interlocked to safely reset the ID counter.
        // Note: do NOT reset to 0 to avoid stale-client ID collisions; keep the counter
        // monotonically increasing. Clients that call GetEventsAfter(oldId) will simply
        // get an empty result until new events come in, which is the correct behavior.
        // Only reset if truly needed (e.g., long-running server overflow guard).
        // Interlocked.Exchange(ref _eventId, 0); // intentionally omitted
    }

    public void SetMaxEvents(int max)
    {
        _maxEvents = Math.Max(100, Math.Min(max, 10000));
    }

    public List<NetMessageEvent> GetEvents(int? count = null)
    {
        return _events.Reverse().Take(count ?? _events.Count).ToList();
    }

    public List<NetMessageEvent> GetEventsAfter(long lastId)
    {
        return _events.Where(e => e.Id > lastId).OrderBy(e => e.Id).ToList();
    }

    public void LogIncomingMessage(string name, string data, int messageId, int playerId, string senderName)
    {
        if (_isPaused) return;
        AddEvent(new NetMessageEvent
        {
            Id = Interlocked.Increment(ref _eventId),
            MessageId = messageId,
            Direction = "incoming",
            Name = name,
            Data = data,
            SenderName = senderName,
            PlayerId = playerId,
            Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
            Size = data?.Length ?? 0
        });
    }

    public void LogOutgoingMessage(string name, string data, int messageId, int playerId)
    {
        if (_isPaused) return;
        AddEvent(new NetMessageEvent
        {
            Id = Interlocked.Increment(ref _eventId),
            MessageId = messageId,
            Direction = "outgoing",
            Name = name,
            Data = data,
            SenderName = "server",
            PlayerId = playerId,
            Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
            Size = data?.Length ?? 0
        });
    }

    private void AddEvent(NetMessageEvent evt)
    {
        _events.Enqueue(evt);
        while (_events.Count > _maxEvents)
            _events.TryDequeue(out _);
        OnNewEvent?.Invoke(evt);
    }

    public void Dispose()
    {
        Clear();
    }
}
