using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SwiftlyS2.Shared;
using CS2ServerGUI.Models;
using CS2ServerGUI.Services;

namespace CS2ServerGUI.Web;

public sealed class WebServerService : IDisposable
{
    private readonly ISwiftlyCore _core;
    private readonly EntityBrowserService _entityBrowser;
    private readonly NetMessageLoggerService _netMessageLogger;
    private readonly ConVarDumperService _conVarDumper;
    private readonly UnlockService _unlockService;
    private readonly PlayerService _playerService;
    private readonly StringTableViewerService _stringTableService;
    private readonly PluginConfig _config;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<Guid, WebSocket> _wsClients = new();
    private string _wwwrootPath = "";
    private readonly Dictionary<string, Func<HttpListenerRequest, Task<object?>>> _getRoutes = new();
    private readonly Dictionary<string, Func<HttpListenerRequest, Task<object?>>> _postRoutes = new();

    public WebServerService(
        ISwiftlyCore core,
        EntityBrowserService entityBrowser,
        NetMessageLoggerService netMessageLogger,
        ConVarDumperService conVarDumper,
        UnlockService unlockService,
        PluginConfig config)
    {
        _core = core;
        _entityBrowser = entityBrowser;
        _netMessageLogger = netMessageLogger;
        _conVarDumper = conVarDumper;
        _unlockService = unlockService;
        _config = config;
        _playerService = new PlayerService(core);
        _stringTableService = new StringTableViewerService(core);

        _netMessageLogger.OnNewEvent += OnNetMessageEvent;
        SetupRoutes();
    }

    public void Start()
    {
        _wwwrootPath = Path.Combine(_core.PluginPath, "wwwroot");
        if (!Directory.Exists(_wwwrootPath))
            _wwwrootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot");

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Parse(_config.BindAddress == "0.0.0.0"
            ? "0.0.0.0"
            : _config.BindAddress == "localhost"
                ? "127.0.0.1"
                : _config.BindAddress), _config.Port);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Start();

        _ = Task.Run(() => AcceptLoop(_cts.Token));
    }

    public void Stop()
    {
        _netMessageLogger.OnNewEvent -= OnNetMessageEvent;
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        foreach (var (_, ws) in _wsClients)
        {
            try { ws.Dispose(); } catch { }
        }
        _wsClients.Clear();
    }

    public void Dispose() => Stop();

    private async Task AcceptLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(token);
                _ = Task.Run(() => HandleClient(client, token), token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    private async Task HandleClient(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, true);

                var requestLine = await reader.ReadLineAsync(token);
                if (string.IsNullOrEmpty(requestLine)) return;

                var parts = requestLine.Split(' ');
                if (parts.Length < 3) return;
                var method = parts[0];
                var rawPath = parts[1];

                // Parse headers
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string? headerLine;
                while (!string.IsNullOrEmpty(headerLine = await reader.ReadLineAsync(token)))
                {
                    var colon = headerLine.IndexOf(':');
                    if (colon > 0)
                        headers[headerLine[..colon].Trim()] = headerLine[(colon + 1)..].Trim();
                }

                // Check for WebSocket upgrade
                if (headers.TryGetValue("Upgrade", out var upgrade) &&
                    upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase) &&
                    rawPath.StartsWith("/ws/"))
                {
                    await HandleWebSocketUpgrade(stream, reader, headers, token);
                    return;
                }

                // Parse path and query
                var path = rawPath;
                var query = "";
                var qIdx = rawPath.IndexOf('?');
                if (qIdx >= 0)
                {
                    path = rawPath[..qIdx];
                    query = rawPath[(qIdx + 1)..];
                }

                // Token check for API and WebSocket routes
                if (!string.IsNullOrEmpty(_config.Token) &&
                    (path.StartsWith("/api/") || path.StartsWith("/ws/")))
                {
                    if (!CheckToken(query, headers, _config.Token))
                    {
                        if (path.StartsWith("/ws/"))
                        {
                            var badReq = "HTTP/1.1 401 Unauthorized\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\nToken required";
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(badReq), token);
                        }
                        else
                        {
                            await SendJsonResponse(stream, new { error = "Token required" }, token, 401);
                        }
                        return;
                    }
                }

                // Static file serving (non-API, non-WS paths)
                if (method == "GET" && !path.StartsWith("/api/") && !path.StartsWith("/ws/"))
                {
                    await ServeStaticFile(stream, path, token);
                    return;
                }

                // Read body for POST
                string? body = null;
                if (method == "POST" && headers.TryGetValue("Content-Length", out var clStr) && int.TryParse(clStr, out var cl))
                {
                    var bodyBuf = new char[cl];
                    await reader.ReadBlockAsync(bodyBuf, 0, cl);
                    body = new string(bodyBuf);
                }

                // API route
                var response = await HandleRoute(method, path, query, body);
                await SendJsonResponse(stream, response, token);
            }
            catch { }
        }
    }

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "application/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".svg"] = "image/svg+xml",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".txt"] = "text/plain; charset=utf-8",
    };

    private async Task ServeStaticFile(NetworkStream stream, string path, CancellationToken token)
    {
        if (path == "/" || string.IsNullOrEmpty(path)) path = "/index.html";
        var filePath = Path.GetFullPath(Path.Combine(_wwwrootPath, path.TrimStart('/')));

        // Security: ensure path is within wwwroot (case-insensitive on Windows)
        if (!filePath.StartsWith(_wwwrootPath, StringComparison.OrdinalIgnoreCase))
        {
            await SendNotFound(stream, token);
            return;
        }

        if (!File.Exists(filePath))
        {
            await SendNotFound(stream, token);
            return;
        }

        var ext = Path.GetExtension(filePath);
        var contentType = ContentTypes.GetValueOrDefault(ext, "application/octet-stream");
        var fileBytes = await File.ReadAllBytesAsync(filePath, token);
        var header = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {fileBytes.Length}\r\nConnection: close\r\nCache-Control: public, max-age=3600\r\nAccess-Control-Allow-Origin: *\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
        await stream.WriteAsync(fileBytes, token);
    }

    private static async Task SendJsonResponse(NetworkStream stream, object? data, CancellationToken token, int statusCode = 200)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(data ?? new { }, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        });
        var bytes = Encoding.UTF8.GetBytes(json);
        var statusText = statusCode switch { 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "OK" };
        var header = $"HTTP/1.1 {statusCode} {statusText}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\nAccess-Control-Allow-Origin: *\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
        await stream.WriteAsync(bytes, token);
    }

    private static async Task SendNotFound(NetworkStream stream, CancellationToken token)
    {
        var body = Encoding.UTF8.GetBytes("{\"error\":\"Not found\"}");
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 404 Not Found\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
    }

    private async Task HandleWebSocketUpgrade(NetworkStream stream, StreamReader reader, Dictionary<string, string> headers, CancellationToken token)
    {
        // Perform WebSocket handshake
        var key = headers.GetValueOrDefault("Sec-WebSocket-Key", "");
        var acceptKey = Convert.ToBase64String(
            System.Security.Cryptography.SHA1.HashData(
                Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));

        var response = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {acceptKey}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token);

        var ws = WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(30));
        var wsId = Guid.NewGuid();
        _wsClients.TryAdd(wsId, ws);

        try
        {
            var buffer = new byte[4096];
            while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", token);
                    break;
                }
            }
        }
        catch { }
        finally
        {
            _wsClients.TryRemove(wsId, out _);
            try { ws.Dispose(); } catch { }
        }
    }

    private Task<object?> HandleRoute(string method, string path, string query, string? body)
    {
        var routes = method == "POST" ? _postRoutes : _getRoutes;

        foreach (var (pattern, handler) in routes)
        {
            var match = MatchRoute(pattern, path, out var routeParams);
            if (match)
            {
                var req = new HttpListenerRequest(path, query, body ?? "", routeParams);
                return handler(req);
            }
        }

        return Task.FromResult<object?>(new { error = "Not found", path });
    }

    private static bool MatchRoute(string pattern, string path, out Dictionary<string, string> routeParams)
    {
        routeParams = new Dictionary<string, string>();
        var patternParts = pattern.TrimStart('/').Split('/');
        var pathParts = path.TrimStart('/').Split('/');

        if (patternParts.Length != pathParts.Length) return false;

        for (int i = 0; i < patternParts.Length; i++)
        {
            if (patternParts[i].StartsWith('{') && patternParts[i].EndsWith('}'))
            {
                var name = patternParts[i][1..^1];
                var colon = name.IndexOf(':');
                if (colon > 0) name = name[..colon];
                routeParams[name] = Uri.UnescapeDataString(pathParts[i]);
            }
            else if (!string.Equals(patternParts[i], pathParts[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private void SetupRoutes()
    {
        _getRoutes["/api/status"] = _ => Task.FromResult<object?>(SafeCall(() => {
            var s = _entityBrowser.GetServerStatus();
            s.MapName = CS2ServerGUIPlugin.CurrentMapName ?? "";
            s.IsEventLogging = !_netMessageLogger.IsPaused;
            return s;
        }));
        _getRoutes["/api/entities"] = _ => Task.FromResult<object?>(SafeCall(() => _entityBrowser.GetAllEntities()));
        _getRoutes["/api/entities/{idx:int}"] = req =>
        {
            var idxStr = req.RouteParams.GetValueOrDefault("idx", "0");
            return Task.FromResult<object?>(uint.TryParse(idxStr, out var idx)
                ? SafeCall(() => _entityBrowser.GetEntityFields(idx))
                : new List<SchemaFieldInfo>());
        };
        _getRoutes["/api/entity/{ptr}"] = req =>
        {
            var ptr = req.RouteParams.GetValueOrDefault("ptr", "");
            return Task.FromResult<object?>(SafeCall(() => _entityBrowser.GetEntityFieldsByPtr(ptr)));
        };
        _getRoutes["/api/entityclasses"] = _ => Task.FromResult<object?>(SafeCall(() => _entityBrowser.GetEntityClasses()));
        _getRoutes["/api/players"] = _ => Task.FromResult<object?>(SafeCall(() => _playerService.GetAllPlayers()));
        _getRoutes["/api/stringtables"] = _ => Task.FromResult<object?>(SafeCall(() => _stringTableService.GetAllTables()));
        _getRoutes["/api/stringtables/{name}"] = req =>
        {
            var name = req.RouteParams.GetValueOrDefault("name", "");
            return Task.FromResult<object?>(SafeCall(() => _stringTableService.GetTableStrings(name)));
        };
        _getRoutes["/api/convars"] = _ => Task.FromResult<object?>(SafeCall(() => _conVarDumper.GetAllConVars()));
        _getRoutes["/api/commands"] = _ => Task.FromResult<object?>(SafeCall(() => _conVarDumper.GetAllCommands()));
        _getRoutes["/api/events"] = _ => Task.FromResult<object?>(_netMessageLogger.GetEvents(200));
        _getRoutes["/api/events/after/{lastId:long}"] = req =>
        {
            var lastStr = req.RouteParams.GetValueOrDefault("lastId", "0");
            return Task.FromResult<object?>(long.TryParse(lastStr, out var lastId)
                ? _netMessageLogger.GetEventsAfter(lastId)
                : new List<NetMessageEvent>());
        };
        _getRoutes["/api/events/clear"] = _ =>
        {
            _netMessageLogger.Clear();
            return Task.FromResult<object?>(new { success = true });
        };
        _getRoutes["/api/events/pause"] = _ =>
        {
            _netMessageLogger.Pause();
            return Task.FromResult<object?>(new { success = true, paused = true });
        };
        _getRoutes["/api/events/resume"] = _ =>
        {
            _netMessageLogger.Resume();
            return Task.FromResult<object?>(new { success = true, paused = false });
        };

        _postRoutes["/api/unlock/commands"] = _ => Task.FromResult<object?>(SafeCall(() => _unlockService.UnlockAllCommands()));
        _postRoutes["/api/unlock/convars"] = _ => Task.FromResult<object?>(SafeCall(() => _unlockService.UnlockAllConVars()));
    }

    private static object SafeCall(Func<object> func)
    {
        try { return func(); }
        catch (Exception ex) { return new { error = ex.Message }; }
    }

    private static bool CheckToken(string query, Dictionary<string, string> headers, string expected)
    {
        var token = ParseQueryParam(query, "token");
        if (string.Equals(token, expected, StringComparison.Ordinal))
            return true;
        var cookie = GetCookie(headers, "cs2gui_token");
        return string.Equals(cookie, expected, StringComparison.Ordinal);
    }

    private static string ParseQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return "";
        foreach (var pair in query.Split('&'))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) continue;
            var k = Uri.UnescapeDataString(pair[..eq]);
            var v = eq + 1 < pair.Length ? Uri.UnescapeDataString(pair[(eq + 1)..]) : "";
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return v;
        }
        return "";
    }

    private static string GetCookie(Dictionary<string, string> headers, string name)
    {
        if (!headers.TryGetValue("Cookie", out var cookieHeader))
            return "";
        foreach (var cookie in cookieHeader.Split(';'))
        {
            var eq = cookie.IndexOf('=');
            if (eq < 0) continue;
            var k = cookie[..eq].Trim();
            var v = eq + 1 < cookie.Length ? cookie[(eq + 1)..].Trim() : "";
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase))
                return v;
        }
        return "";
    }

    private void OnNetMessageEvent(NetMessageEvent evt)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(evt);
        var bytes = Encoding.UTF8.GetBytes(json);

        foreach (var (id, ws) in _wsClients)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    _ = ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
                }
            }
            catch
            {
                _wsClients.TryRemove(id, out _);
                try { ws.Dispose(); } catch { }
            }
        }
    }
}

public sealed class HttpListenerRequest
{
    public string Path { get; }
    public string QueryString { get; }
    public string Body { get; }
    public Dictionary<string, string> RouteParams { get; }

    public HttpListenerRequest(string path, string queryString, string body, Dictionary<string, string> routeParams)
    {
        Path = path;
        QueryString = queryString;
        Body = body;
        RouteParams = routeParams;
    }
}
