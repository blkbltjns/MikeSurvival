#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class LiveDevBridge
{
    private readonly struct HeaderReadResult
    {
        public readonly string Headers;
        public readonly byte[] Leftover;
        public readonly int LeftoverLen;
        public readonly bool TooLarge;

        public HeaderReadResult(string headers, byte[] leftover, int leftoverLen, bool tooLarge)
        {
            Headers = headers;
            Leftover = leftover;
            LeftoverLen = leftoverLen;
            TooLarge = tooLarge;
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
            catch (Exception ex)
            {
                if (_running)
                    GD.PrintErr($"[LiveDevBridge] Accept error: {ex.Message}");
                continue;
            }

            try
            {
                _readGate.Wait(_disposeCts.Token);
            }
            catch (OperationCanceledException)
            {
                CloseClientQuietly(client);
                break;
            }
            catch (ObjectDisposedException)
            {
                CloseClientQuietly(client);
                break;
            }

            if (!TryStartTrackedIoTask(() => ReadAndEnqueueClientAsync(client)))
            {
                ReleaseReadGateQuietly();
                CloseClientQuietly(client);
            }
        }
    }

    private bool TryStartTrackedIoTask(Func<Task> taskFactory)
    {
        lock (_ioLifecycleLock)
        {
            if (_disposed)
                return false;
            try
            {
                Task ioTask = Task.Run(taskFactory);
                if (_activeIoTasks.TryAdd(ioTask, 0))
                {
                    _ = ioTask.ContinueWith(
                        static (completed, state) => ((ConcurrentDictionary<Task, byte>)state!).TryRemove(completed, out _),
                        _activeIoTasks,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private void ReleaseReadGateQuietly()
    {
        try { _readGate.Release(); }
        catch (ObjectDisposedException) { }
    }

    private void ReleaseWriteGateQuietly()
    {
        try { _writeGate.Release(); }
        catch (ObjectDisposedException) { }
    }

    private static void CloseClientQuietly(TcpClient? client)
    {
        try { client?.Close(); } catch { }
    }

    private async Task ReadAndEnqueueClientAsync(TcpClient client)
    {
        PendingRequest? pending = null;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            timeoutCts.CancelAfter(ReadTimeout);
            CancellationToken ct = timeoutCts.Token;

            NetworkStream stream = client.GetStream();
            HeaderReadResult headerRead = await ReadHeadersAsync(stream, ct).ConfigureAwait(false);
            if (headerRead.TooLarge)
            {
                SendJson(client, 431, new { ok = false, error = $"HTTP headers exceed {MaxHttpHeaderBytes} byte limit." });
                return;
            }
            if (headerRead.Headers.Length == 0)
            {
                CloseClientQuietly(client);
                return;
            }

            string[] lines = headerRead.Headers.Split("\r\n", StringSplitOptions.None);
            string[] reqLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (reqLine.Length != 3
                || string.IsNullOrWhiteSpace(reqLine[0])
                || !reqLine[1].StartsWith('/')
                || !reqLine[2].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
            {
                SendJson(client, 400, new { ok = false, error = "Malformed HTTP request line." });
                return;
            }

            string method = reqLine[0].ToUpperInvariant();
            string target = reqLine[1];
            int qIdx = target.IndexOf('?');
            string path = (qIdx >= 0 ? target[..qIdx] : target).TrimEnd('/');
            string query = qIdx >= 0 ? target[qIdx..] : "";

            string? hostHeader = null;
            string? originHeader = null;
            string? xTokenHeader = null;
            string? authHeader = null;
            int contentLength = 0;
            bool seenContentLength = false;
            bool seenHost = false;
            bool seenOrigin = false;

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string hName = lines[i][..colon].Trim();
                string hVal = lines[i][(colon + 1)..].Trim();

                if (hName.Equals("Host", StringComparison.OrdinalIgnoreCase))
                {
                    if (seenHost)
                    {
                        SendJson(client, 403, new { ok = false, error = "Duplicate Host header rejected." });
                        return;
                    }
                    seenHost = true;
                    hostHeader = hVal;
                }
                else if (hName.Equals("Origin", StringComparison.OrdinalIgnoreCase))
                {
                    if (seenOrigin)
                    {
                        SendJson(client, 403, new { ok = false, error = "Duplicate Origin header rejected." });
                        return;
                    }
                    seenOrigin = true;
                    originHeader = hVal;
                }
                else if (hName.Equals("X-Live-Bridge-Token", StringComparison.OrdinalIgnoreCase))
                {
                    xTokenHeader = hVal;
                }
                else if (hName.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                {
                    authHeader = hVal;
                }
                else if (hName.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                {
                    SendJson(client, 501, new { ok = false, error = "Transfer-Encoding is not supported; send an explicit Content-Length." });
                    return;
                }
                else if (hName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(hVal, out int parsedCl) || parsedCl < 0 || (seenContentLength && parsedCl != contentLength))
                    {
                        SendJson(client, 400, new { ok = false, error = "Invalid Content-Length header." });
                        return;
                    }
                    seenContentLength = true;
                    contentLength = parsedCl;
                }
            }

            if (!LiveDevBridgeSecurity.TryValidateLoopbackHost(hostHeader))
            {
                SendJson(client, 403, new { ok = false, error = "Forbidden: missing or non-loopback Host header." });
                return;
            }

            if (originHeader != null && !LiveDevBridgeSecurity.TryValidateLoopbackOrigin(originHeader))
            {
                SendJson(client, 403, new { ok = false, error = "Forbidden: non-loopback Origin header." });
                return;
            }

            if (!LiveDevBridgeSecurity.TryValidateAuthToken(_authToken, xTokenHeader, authHeader))
            {
                SendJson(client, 401, new { ok = false, error = "Unauthorized: missing or invalid live-bridge token." });
                return;
            }

            if (contentLength > MaxHttpContentLengthBytes)
            {
                SendJson(client, 413, new { ok = false, error = $"Content-Length {contentLength} exceeds {MaxHttpContentLengthBytes} byte limit." });
                return;
            }

            string body = "";
            if (contentLength > 0)
            {
                byte[] bodyBytes = new byte[contentLength];
                int copied = Math.Min(headerRead.LeftoverLen, contentLength);
                if (copied > 0)
                    Buffer.BlockCopy(headerRead.Leftover, 0, bodyBytes, 0, copied);
                int offset = copied;
                while (offset < contentLength)
                {
                    int n = await stream.ReadAsync(bodyBytes.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
                    if (n <= 0)
                        throw new IOException("Unexpected EOF while reading request body.");
                    offset += n;
                }
                body = Encoding.UTF8.GetString(bodyBytes, 0, offset);
            }

            if (_disposed)
            {
                CloseClientQuietly(client);
                return;
            }

            pending = new PendingRequest
            {
                Client = client,
                Method = method,
                Path = path,
                Query = query,
                Body = body,
            };
        }
        catch (ObjectDisposedException)
        {
            CloseClientQuietly(client);
        }
        catch (OperationCanceledException)
        {
            bool cancelledOnDispose = false;
            try { cancelledOnDispose = _disposed || _disposeCts.IsCancellationRequested; }
            catch (ObjectDisposedException) { cancelledOnDispose = true; }
            if (cancelledOnDispose)
                CloseClientQuietly(client);
            else
                SendJson(client, 400, new { ok = false, error = "Timed out while reading HTTP request." });
        }
        catch (Exception ex)
        {
            SendJson(client, 400, new { ok = false, error = $"Failed to read request: {ex.Message}" });
        }
        finally
        {
            ReleaseReadGateQuietly();
        }

        if (pending != null)
        {
            if (_disposed)
            {
                CloseClientQuietly(pending.Client);
                return;
            }
            if (Interlocked.Increment(ref _queuedCount) > MaxPendingRequests)
            {
                Interlocked.Decrement(ref _queuedCount);
                SendJson(pending.Client, 503, new { ok = false, error = "Server busy: request queue is full." });
                return;
            }
            _queue.Enqueue(pending);
            if (_disposed)
            {
                while (_queue.TryDequeue(out PendingRequest? leftoverReq))
                {
                    Interlocked.Decrement(ref _queuedCount);
                    CloseClientQuietly(leftoverReq.Client);
                }
            }
        }
    }

    private static async Task<HeaderReadResult> ReadHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream(1024);
        byte[] buf = new byte[1024];

        while (ms.Length <= MaxHttpHeaderBytes)
        {
            int prevLen = (int)ms.Length;
            int maxRead = Math.Min(buf.Length, MaxHttpHeaderBytes + 1 - prevLen);
            int n = await stream.ReadAsync(buf.AsMemory(0, maxRead), ct).ConfigureAwait(false);
            if (n <= 0)
                break;
            ms.Write(buf, 0, n);
            byte[] data = ms.GetBuffer();
            int len = (int)ms.Length;
            int scanStart = Math.Max(0, prevLen - 3);
            for (int i = scanStart; i <= len - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                {
                    if (i > MaxHttpHeaderBytes)
                        return new HeaderReadResult("", Array.Empty<byte>(), 0, tooLarge: true);
                    int bodyStart = i + 4;
                    int leftoverLen = len - bodyStart;
                    byte[] leftover = Array.Empty<byte>();
                    if (leftoverLen > 0)
                    {
                        leftover = new byte[leftoverLen];
                        Buffer.BlockCopy(data, bodyStart, leftover, 0, leftoverLen);
                    }
                    return new HeaderReadResult(Encoding.ASCII.GetString(data, 0, i), leftover, leftoverLen, tooLarge: false);
                }
            }
            if (len > MaxHttpHeaderBytes)
                return new HeaderReadResult("", Array.Empty<byte>(), 0, tooLarge: true);
        }

        return new HeaderReadResult("", Array.Empty<byte>(), 0, tooLarge: ms.Length > MaxHttpHeaderBytes);
    }

    private static (byte[] HeaderBytes, byte[] BodyBytes) SerializeResponseBytes(int statusCode, object payload, string? extraHeaders)
    {
        string reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            409 => "Conflict",
            411 => "Length Required",
            413 => "Payload Too Large",
            429 => "Too Many Requests",
            431 => "Request Header Fields Too Large",
            500 => "Internal Server Error",
            501 => "Not Implemented",
            503 => "Service Unavailable",
            _ => "Internal Server Error",
        };
        string json = JsonSerializer.Serialize(payload);
        byte[] bodyBytes = Encoding.UTF8.GetBytes(json);
        string header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            (string.IsNullOrEmpty(extraHeaders) ? "" : extraHeaders) +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";
        return (Encoding.ASCII.GetBytes(header), bodyBytes);
    }

    private static void WriteResponseSync(TcpClient client, byte[] headerBytes, byte[] bodyBytes, int sendTimeoutMs)
    {
        try
        {
            client.SendTimeout = sendTimeoutMs;
            NetworkStream stream = client.GetStream();
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }
        catch
        {
            // Client already disconnected.
        }
        finally
        {
            CloseClientQuietly(client);
        }
    }

    private async Task WriteResponseAsync(TcpClient client, byte[] headerBytes, byte[] bodyBytes)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            timeoutCts.CancelAfter(WriteTimeout);
            CancellationToken ct = timeoutCts.Token;

            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(headerBytes.AsMemory(), ct).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes.AsMemory(), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Client disconnected or bridge is shutting down.
        }
        finally
        {
            CloseClientQuietly(client);
            ReleaseWriteGateQuietly();
        }
    }

    private void SendJsonSync(TcpClient client, int statusCode, object payload, string? extraHeaders = null)
    {
        (byte[] headerBytes, byte[] bodyBytes) = SerializeResponseBytes(statusCode, payload, extraHeaders);
        WriteResponseSync(client, headerBytes, bodyBytes, sendTimeoutMs: 1000);
    }

    private void SendJson(TcpClient client, int statusCode, object payload, string? extraHeaders = null)
    {
        if (_disposed)
        {
            CloseClientQuietly(client);
            return;
        }
        (byte[] headerBytes, byte[] bodyBytes) = SerializeResponseBytes(statusCode, payload, extraHeaders);
        bool acquired;
        try
        {
            acquired = _writeGate.Wait(0);
        }
        catch (ObjectDisposedException)
        {
            CloseClientQuietly(client);
            return;
        }
        if (!acquired)
        {
            CloseClientQuietly(client);
            return;
        }
        if (!TryStartTrackedIoTask(() => WriteResponseAsync(client, headerBytes, bodyBytes)))
        {
            ReleaseWriteGateQuietly();
            CloseClientQuietly(client);
        }
    }
}
