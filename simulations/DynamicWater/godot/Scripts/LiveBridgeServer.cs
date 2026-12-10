using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using Godot;

namespace DynamicWaterSandbox;

/// <summary>
/// Minimal localhost HTTP dev bridge enabled via <c>--live-bridge [port]</c>.
/// Supports <c>/status</c>, <c>/screenshot</c>, <c>/action</c>, and <c>/quit</c>.
/// </summary>
public sealed class LiveBridgeServer : IDisposable
{
    private sealed class PendingRequest
    {
        public TcpClient Client = null!;
        public string Method = "GET";
        public string Path = "/";
        public string Query = "";
        public string Body = "";
    }

    private sealed class PendingShot
    {
        public TcpClient Client = null!;
        public string OutputPath = "";
        public int RemainingFrames;
    }

    private readonly DynamicWaterSandboxMain _main;
    private readonly int _port;
    private readonly TcpListener _listener;
    private readonly Thread _acceptThread;
    private readonly ConcurrentQueue<PendingRequest> _queue = new();
    private readonly List<PendingShot> _pendingShots = new();
    private volatile bool _running;
    private bool _disposed;

    public LiveBridgeServer(DynamicWaterSandboxMain main, int port)
    {
        _main = main;
        _port = port;
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _running = true;

        _acceptThread = new Thread(AcceptLoop)
        {
            IsBackground = true,
            Name = $"DynamicWaterBridge-{_port}"
        };
        _acceptThread.Start();
        GD.Print($"[LiveBridge] Listening on http://127.0.0.1:{_port}/");
    }

    public void Poll()
    {
        while (_queue.TryDequeue(out PendingRequest? req))
        {
            HandleRequest(req);
        }

        for (int i = _pendingShots.Count - 1; i >= 0; i--)
        {
            PendingShot shot = _pendingShots[i];
            if (shot.RemainingFrames > 0)
            {
                shot.RemainingFrames--;
                continue;
            }

            _pendingShots.RemoveAt(i);
            CaptureAndRespond(shot);
        }
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                NetworkStream stream = client.GetStream();
                string rawHeaders = ReadHeaders(stream, out byte[] leftover, out int leftoverLen);
                if (rawHeaders.Length == 0)
                {
                    client.Close();
                    continue;
                }

                string[] lines = rawHeaders.Split("\r\n", StringSplitOptions.None);
                string[] reqLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                string method = reqLine.Length > 0 ? reqLine[0].ToUpperInvariant() : "GET";
                string target = reqLine.Length > 1 ? reqLine[1] : "/";

                int contentLen = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(lines[i].Substring("Content-Length:".Length).Trim(), out contentLen);
                    }
                }

                string body = "";
                if (contentLen > 0)
                {
                    byte[] bodyBytes = ReadBody(stream, contentLen, leftover, leftoverLen);
                    body = Encoding.UTF8.GetString(bodyBytes);
                }

                int qIdx = target.IndexOf('?');
                string path = qIdx >= 0 ? target.Substring(0, qIdx) : target;
                string query = qIdx >= 0 ? target.Substring(qIdx + 1) : "";

                _queue.Enqueue(new PendingRequest
                {
                    Client = client,
                    Method = method,
                    Path = path,
                    Query = query,
                    Body = body
                });
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[LiveBridge] Request parse error: {ex.Message}");
                try { client.Close(); } catch { }
            }
        }
    }

    private void HandleRequest(PendingRequest req)
    {
        try
        {
            if (req.Method == "GET" && req.Path == "/status")
            {
                string json = _main.BuildStatusJson();
                WriteJsonResponse(req.Client, 200, json);
                return;
            }

            if (req.Method == "GET" && req.Path == "/screenshot")
            {
                string? outputPath = GetQueryParam(req.Query, "path");
                if (string.IsNullOrWhiteSpace(outputPath))
                {
                    WriteJsonResponse(req.Client, 400, "{\"ok\":false,\"error\":\"missing path query parameter\"}");
                    return;
                }
                _pendingShots.Add(new PendingShot
                {
                    Client = req.Client,
                    OutputPath = outputPath,
                    RemainingFrames = 2
                });
                return;
            }

            if (req.Method == "POST" && req.Path == "/action")
            {
                using JsonDocument doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.Body) ? "{}" : req.Body);
                string resultJson = _main.ExecuteBridgeAction(doc.RootElement);
                WriteJsonResponse(req.Client, 200, resultJson);
                return;
            }

            if (req.Method == "GET" && req.Path == "/quit")
            {
                WriteJsonResponse(req.Client, 200, "{\"ok\":true,\"quitting\":true}");
                _main.GetTree().Quit();
                return;
            }

            WriteJsonResponse(req.Client, 404, "{\"ok\":false,\"error\":\"not found\"}");
        }
        catch (Exception ex)
        {
            WriteJsonResponse(req.Client, 500, JsonSerializer.Serialize(new { ok = false, error = ex.Message }));
        }
    }

    private void CaptureAndRespond(PendingShot shot)
    {
        try
        {
            string fullPath = Path.GetFullPath(shot.OutputPath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            Image img = _main.GetViewport().GetTexture().GetImage();
            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            Error err = ext == ".jpg" || ext == ".jpeg"
                ? img.SaveJpg(fullPath, 0.92f)
                : img.SavePng(fullPath);

            if (err != Error.Ok)
                WriteJsonResponse(shot.Client, 500, JsonSerializer.Serialize(new { ok = false, error = err.ToString() }));
            else
                WriteJsonResponse(shot.Client, 200, JsonSerializer.Serialize(new { ok = true, path = fullPath, width = img.GetWidth(), height = img.GetHeight() }));
        }
        catch (Exception ex)
        {
            WriteJsonResponse(shot.Client, 500, JsonSerializer.Serialize(new { ok = false, error = ex.Message }));
        }
    }

    private static string? GetQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return null;
        string[] parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (string part in parts)
        {
            int eq = part.IndexOf('=');
            if (eq < 0) continue;
            string k = Uri.UnescapeDataString(part.Substring(0, eq));
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
        }
        return null;
    }

    private static string ReadHeaders(NetworkStream stream, out byte[] leftover, out int leftoverLen)
    {
        var buf = new byte[8192];
        int total = 0;
        leftover = Array.Empty<byte>();
        leftoverLen = 0;

        while (total < buf.Length)
        {
            int read = stream.Read(buf, total, buf.Length - total);
            if (read <= 0) break;
            total += read;

            for (int i = 0; i <= total - 4; i++)
            {
                if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                {
                    int headerEnd = i + 4;
                    leftoverLen = total - headerEnd;
                    if (leftoverLen > 0)
                    {
                        leftover = new byte[leftoverLen];
                        Buffer.BlockCopy(buf, headerEnd, leftover, 0, leftoverLen);
                    }
                    return Encoding.ASCII.GetString(buf, 0, i);
                }
            }
        }
        return "";
    }

    private static byte[] ReadBody(NetworkStream stream, int contentLen, byte[] leftover, int leftoverLen)
    {
        byte[] body = new byte[contentLen];
        int copied = Math.Min(contentLen, leftoverLen);
        if (copied > 0)
            Buffer.BlockCopy(leftover, 0, body, 0, copied);

        int offset = copied;
        while (offset < contentLen)
        {
            int read = stream.Read(body, offset, contentLen - offset);
            if (read <= 0) break;
            offset += read;
        }
        return body;
    }

    private static void WriteJsonResponse(TcpClient client, int statusCode, string json)
    {
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            string statusText = statusCode switch
            {
                200 => "OK",
                400 => "Bad Request",
                404 => "Not Found",
                _ => "Internal Server Error"
            };
            string header =
                $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {payload.Length}\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            NetworkStream stream = client.GetStream();
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }
        catch { }
        finally
        {
            try { client.Close(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try { _listener.Stop(); } catch { }
        try { _acceptThread.Join(500); } catch { }
    }
}
