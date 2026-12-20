using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GeminiAssistant;

/// <summary>
/// Минимальный MCP-клиент (Model Context Protocol) поверх stdio.
/// Запускает сервер (.NET exe или node скрипт), общается JSON-RPC 2.0,
/// получает список инструментов и вызывает их.
/// </summary>
public sealed class McpClient : IDisposable
{
    private readonly Process _process;
    private readonly StreamWriter _stdin;
    private readonly Stream _stdout;
    private int _requestId = 0;
    private bool _initialized = false;

    private readonly ConcurrentDictionary<int, TaskCompletionSource<string>> _pending = new();

    public string ServerName { get; }
    public List<McpTool> Tools { get; } = new();

    public McpClient(string serverName, string command, IEnumerable<string> args)
    {
        ServerName = serverName;

        var psi = new ProcessStartInfo
        {
            FileName = command,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.ErrorDataReceived += (_, e) => { /* stderr сервера — логи, не участвуют в протоколе */ };
        _process.Start();
        _process.BeginErrorReadLine();

        _stdin = _process.StandardInput;
        _stdout = _process.StandardOutput.BaseStream;

        var readerThread = new Thread(ReadLoop) { IsBackground = true, Name = $"McpReader-{serverName}" };
        readerThread.Start();
    }

    private void ReadLoop()
    {
        try
        {
            using var reader = new StreamReader(_stdout, new UTF8Encoding(false));
            while (!reader.EndOfStream)
            {
                string? line = reader.ReadLine();
                if (string.IsNullOrWhiteSpace(line)) continue;

                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch { continue; } // не наш формат — пропускаем

                using (doc)
                {
                    var root = doc.RootElement;

                    // Ответ на наш запрос?
                    if (root.TryGetProperty("id", out var idProp) &&
                        idProp.TryGetInt32(out int id) &&
                        _pending.TryRemove(id, out var tcs))
                    {
                        tcs.TrySetResult(root.GetRawText());
                        continue;
                    }

                    // Уведомления/запросы сервера (ping, logging и т.п.) — игнорируем.
                }
            }
        }
        catch
        {
            // процесс завершился — все ожидающие запросы упадут по таймауту
        }
        finally
        {
            foreach (var tcs in _pending.Values)
                tcs.TrySetException(new IOException("MCP-сервер завершил работу."));
            _pending.Clear();
        }
    }

    private async Task<string> SendRequestAsync(string method, object? @params, int timeoutMs = 30000)
    {
        int id = Interlocked.Increment(ref _requestId);
        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        if (@params != null) payload["params"] = @params;

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        string json = JsonSerializer.Serialize(payload);
        lock (_stdin)
        {
            _stdin.WriteLine(json);
            _stdin.Flush();
        }

        using var cts = new CancellationTokenSource(timeoutMs);
        await using (cts.Token.Register(() => tcs.TrySetCanceled()))
        {
            return await tcs.Task;
        }
    }

    private void SendNotification(string method, object? @params = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };
        if (@params != null) payload["params"] = @params;

        lock (_stdin)
        {
            _stdin.WriteLine(JsonSerializer.Serialize(payload));
            _stdin.Flush();
        }
    }

    /// <summary>Ручка запуска: .NET exe / dll, node-скрипт, иначе shell-команда.</summary>
    public static McpClient Launch(string name, string command, string arguments = "")
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(arguments))
            parts.AddRangeSplit(arguments);

        string file = command;
        if (command.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            parts.Insert(0, command);
            file = "dotnet";
        }
        else if (command.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                 command.Equals("npx", StringComparison.OrdinalIgnoreCase) ||
                 command.Equals("node", StringComparison.OrdinalIgnoreCase))
        {
            if (!command.Equals("node", StringComparison.OrdinalIgnoreCase))
            {
                parts.Insert(0, command);
                file = command.Equals("npx", StringComparison.OrdinalIgnoreCase) ? "npx.cmd" : "node";
            }
        }

        return new McpClient(name, file, parts);

    }

    public async Task InitializeAsync()
    {
        if (_initialized) return;

        await SendRequestAsync("initialize", new
        {
            protocolVersion = "2024-11-05",
            capabilities = new { },
            clientInfo = new { name = "VoiceGeminiAssistant", version = "1.0" },
        });

        SendNotification("notifications/initialized");
        _initialized = true;

        await ListToolsAsync();
    }

    public async Task ListToolsAsync()
    {
        Tools.Clear();
        string response = await SendRequestAsync("tools/list", new { });
        using var doc = JsonDocument.Parse(response);
        if (doc.RootElement.TryGetProperty("result", out var result) &&
            result.TryGetProperty("tools", out var tools))
        {
            foreach (var t in tools.EnumerateArray())
            {
                var tool = new McpTool
                {
                    Server = ServerName,
                    Name = t.GetProperty("name").GetString() ?? "",
                    Description = t.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                };
                if (t.TryGetProperty("inputSchema", out var schema))
                    tool.InputSchemaJson = schema.GetRawText();
                if (tool.Name.Length > 0) Tools.Add(tool);
            }
        }
    }

    public async Task<string> CallToolAsync(string toolName, Dictionary<string, object?> arguments, int timeoutMs = 60000)
    {
        string response = await SendRequestAsync("tools/call", new
        {
            name = toolName,
            arguments,
        }, timeoutMs);

        using var doc = JsonDocument.Parse(response);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var err))
            return $"[Ошибка MCP] {err}";

        var sb = new StringBuilder();
        if (root.TryGetProperty("result", out var result))
        {
            bool isError = result.TryGetProperty("isError", out var ie) && ie.GetBoolean();
            if (result.TryGetProperty("content", out var content))
            {
                foreach (var item in content.EnumerateArray())
                {
                    if (item.TryGetProperty("type", out var type) &&
                        type.GetString() == "text" &&
                        item.TryGetProperty("text", out var text))
                    {
                        sb.AppendLine(text.GetString());
                    }
                }
            }
            if (sb.Length == 0) sb.AppendLine(result.GetRawText());
            if (isError) sb.Insert(0, "[Инструмент вернул ошибку]\n");
        }
        return sb.ToString().Trim();
    }

    public void Dispose()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
        _process.Dispose();
    }
}

public sealed class McpTool
{
    public string Server { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string InputSchemaJson { get; set; } = "{}";
}

internal static class StringListExtensions
{
    /// <summary>Простое разделение аргументов с поддержкой кавычек.</summary>
    public static void AddRangeSplit(this List<string> list, string arguments)
    {
        var sb = new StringBuilder();
        bool inQuotes = false;
        foreach (char c in arguments)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (c == ' ' && !inQuotes)
            {
                if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) list.Add(sb.ToString());
    }
}
