using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace GeminiAssistant;

/// <summary>
/// Встроенный MCP-сервер поверх stdio: модель может читать/редактировать файлы,
/// выполнять shell-команды и запускать программы — как code-agent в песочнице.
/// Запускается этим же exe с флагом --mcp-server (см. Program.cs).
/// </summary>
public static class BuiltinMcpServer
{
    // Рабочая папка: всё, что вне неё, запрещено (защита от rm -rf C:\).
    private static readonly string WorkDir =
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "workspace");

    public static void Run()
    {
        Directory.CreateDirectory(WorkDir);

        var stdin = Console.OpenStandardInput();
        var stdout = Console.OpenStandardOutput();
        using var reader = new StreamReader(stdin, new UTF8Encoding(false));
        using var writer = new StreamWriter(stdout, new UTF8Encoding(false), 1 << 16) { AutoFlush = false };
        _writeLock = writer;

        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            string response = HandleLine(line);
            if (response == null) continue; // уведомление — ответа нет

            lock (_writeLock)
            {
                writer.WriteLine(response);
                writer.Flush();
            }
        }
    }

    private static object _writeLock = new object();

    private static string? HandleLine(string line)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            var root = doc.RootElement;

            bool hasId = root.TryGetProperty("id", out var idEl);
            string method = root.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";

            object? result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "voice-assistant-tools", version = "1.0" },
                },
                "tools/list" => new { tools = BuildToolList() },
                "tools/call" => HandleToolCall(root),
                "ping" => new { },
                _ => null,
            };

            // Уведомления (notifications/*, без id) не требуют ответа.
            if (!hasId) return null;

            var sb = new StringBuilder();
            sb.Append("{\"jsonrpc\":\"2.0\",\"id\":").Append(idEl.GetRawText());
            if (result == null && method.StartsWith("notifications")) return null;
            if (result == null)
                sb.Append(",\"error\":{\"code\":-32601,\"message\":\"Method not found: ").Append(method).Append("\"}");
            else
                sb.Append(",\"result\":").Append(System.Text.Json.JsonSerializer.Serialize(result));
            sb.Append('}');
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32700,\"message\":\"" +
                   ex.Message.Replace("\"", "'").Replace("\\", "/") + "\"}}";
        }
    }

    private static List<object> BuildToolList()
    {
        return new List<object>
        {
            new
            {
                name = "read_file",
                description = "Прочитать текстовый файл из рабочей папки.",
                inputSchema = ParseSchema("""{"type":"object","properties":{"path":{"type":"string","description":"путь относительно рабочей папки"}},"required":["path"]}"""),
            },
            new
            {
                name = "write_file",
                description = "Создать или полностью перезаписать файл в рабочей папке.",
                inputSchema = ParseSchema("""{"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string"}},"required":["path","content"]}"""),
            },
            new
            {
                name = "edit_file",
                description = "Заменить в файле точное вхождение old_text на new_text (одно уникальное совпадение).",
                inputSchema = ParseSchema("""{"type":"object","properties":{"path":{"type":"string"},"old_text":{"type":"string"},"new_text":{"type":"string"}},"required":["path","old_text","new_text"]}"""),
            },
            new
            {
                name = "list_dir",
                description = "Показать содержимое папки (recursively=false — только верхний уровень).",
                inputSchema = ParseSchema("""{"type":"object","properties":{"path":{"type":"string","description":"папка, '' = корень рабочей папки"},"recursive":{"type":"boolean"}}}"""),
            },
            new
            {
                name = "run_command",
                description = "Выполнить shell-команду (cmd.exe) с таймаутом 60 секунд, вернуть stdout/stderr.",
                inputSchema = ParseSchema("""{"type":"object","properties":{"command":{"type":"string"}},"required":["command"]}"""),
            },
            new
            {
                name = "launch_program",
                description = "Запустить программу/протокол (например 'notepad', 'chrome', 'discord://'). Не блокирует.",
                inputSchema = ParseSchema("""{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}"""),
            },
        };
    }

    private static JsonElement ParseSchema(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    private static object HandleToolCall(JsonElement root)
    {
        var p = root.GetProperty("params");
        string name = p.GetProperty("name").GetString() ?? "";
        var args = p.TryGetProperty("arguments", out var a) ? a : default;

        string GetStr(string prop)
        {
            if (args.ValueKind == System.Text.Json.JsonValueKind.Object &&
                args.TryGetProperty(prop, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                return v.GetString() ?? "";
            return "";
        }

        try
        {
            string text = name switch
            {
                "read_file" => ReadFile(GetStr("path")),
                "write_file" => WriteFile(GetStr("path"), GetStr("content")),
                "edit_file" => EditFile(GetStr("path"), GetStr("old_text"), GetStr("new_text")),
                "list_dir" => ListDir(GetStr("path"), args.TryGetProperty("recursive", out var r) && r.GetBoolean()),
                "run_command" => RunCommand(GetStr("command")),
                "launch_program" => LaunchProgram(GetStr("name")),
                _ => $"Неизвестный инструмент: {name}",
            };
            return new { content = new object[] { new { type = "text", text } }, isError = false };
        }
        catch (Exception ex)
        {
            return new { content = new object[] { new { type = "text", text = $"[Ошибка] {ex.Message}" } }, isError = true };
        }
    }

    private static string SafePath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) throw new ArgumentException("Путь не указан.");
        var full = Path.GetFullPath(Path.Combine(WorkDir, relative.Trim().TrimStart('\\', '/')));
        var workFull = Path.GetFullPath(WorkDir);
        if (!full.StartsWith(workFull, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Доступ за пределы рабочей папки запрещён.");
        return full;
    }

    private static string ReadFile(string path)
    {
        var full = SafePath(path);
        if (!File.Exists(full)) return $"Файл не найден: {path}";
        var text = File.ReadAllText(full);
        const int max = 20000;
        return text.Length > max ? text.Substring(0, max) + "\n…(обрезано)" : text;
    }

    private static string WriteFile(string path, string content)
    {
        var full = SafePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return $"Записано {content.Length} символов в {path}";
    }

    private static string EditFile(string path, string oldText, string newText)
    {
        var full = SafePath(path);
        if (!File.Exists(full)) return $"Файл не найден: {path}";
        var content = File.ReadAllText(full);
        int first = content.IndexOf(oldText, StringComparison.Ordinal);
        if (first < 0) return "old_text не найден в файле — ничего не изменено.";
        int second = content.IndexOf(oldText, first + 1, StringComparison.Ordinal);
        if (second >= 0) return "old_text встречается несколько раз — уточните контекст, замена не выполнена.";
        File.WriteAllText(full, content.Replace(oldText, newText));
        return $"Файл {path} успешно отредактирован (1 замена).";
    }

    private static string ListDir(string path, bool recursive)
    {
        var full = string.IsNullOrWhiteSpace(path) ? Path.GetFullPath(WorkDir) : SafePath(path);
        if (!Directory.Exists(full)) return $"Папка не найдена: {path}";
        var entries = recursive ? Directory.GetFileSystemEntries(full, "*", SearchOption.AllDirectories)
                                : Directory.GetFileSystemEntries(full);
        var sb = new StringBuilder();
        int count = 0;
        foreach (var e in entries)
        {
            if (count++ > 300) { sb.AppendLine("…(слишком много, обрезано)"); break; }
            sb.AppendLine(Path.GetRelativePath(full, e) + (Directory.Exists(e) ? "/" : ""));
        }
        return sb.Length == 0 ? "(пусто)" : sb.ToString();
    }

    private static string RunCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "Команда не указана.";
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c {command}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetFullPath(WorkDir),
        };
        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(60000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return "[Таймаут 60 сек] процесс убит.\n" + stdout;
        }
        var result = $"exit={proc.ExitCode}\n{stdout}";
        if (!string.IsNullOrWhiteSpace(stderr)) result += $"\n[stderr]\n{stderr}";
        const int max = 15000;
        return result.Length > max ? result.Substring(0, max) + "\n…(обрезано)" : result;
    }

    private static string LaunchProgram(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Программа не указана.";
        Process.Start(new ProcessStartInfo { FileName = name, UseShellExecute = true });
        return $"Запущено: {name}";
    }
}
