using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeminiAssistant;

public static class AssistantLogic
{
    private static readonly HttpClient _httpClient = new HttpClient();

    // Модель вынесена в константу: меняется без правки логики запроса.
    public const string ModelId = "google/gemini-3.5-flash-lite";

    
    public enum AssistantMode
    {
        General,    
        Teacher,    
        Coder,      
        Translator  
    }

    public static bool TryHandleLocalCommand(string prompt, Action<string> appendLine, Func<string, bool> openProgram)
    {
        var text = prompt.ToLowerInvariant();

        if (text.Contains("открой") || text.Contains("запусти") || text.Contains("включи"))
        {
            if (text.Contains("дискорд") || text.Contains("дискорт") || text.Contains("дс"))
                return openProgram("discord");
            if (text.Contains("телеграм") || text.Contains("телега") || text.Contains("tg"))
                return openProgram("telegram");
            if (text.Contains("браузер") || text.Contains("хром"))
                return openProgram("chrome");
            if (text.Contains("код") || text.Contains("vscode") || text.Contains("студио"))
                return openProgram("vscode");
        }

        return false;
    }

    
    public static async Task<string> AskGeminiAsync(
        string prompt, 
        string apiKey, 
        AssistantMode mode = AssistantMode.General, 
        Image? imageAttachment = null,
        System.Collections.Generic.IReadOnlyList<McpTool>? tools = null,
        Func<McpTool, System.Collections.Generic.Dictionary<string, object?>, Task<string>>? toolExecutor = null,
        Action<string>? onLog = null,
        int maxToolRounds = 8)
    {
        string systemInstruction = mode switch
        {
            AssistantMode.Teacher => "Ты — терпеливый преподаватель. Объясняй всё максимально понятно, с примерами и без лишней сложной терминологии.",
            AssistantMode.Coder => "Ты — Senior Developer. Отвечай лаконично, приводи чистый код C#/Python/C++ и объясняй ключевые моменты.",
            AssistantMode.Translator => "Ты — профессиональный переводчик. Переводи текст точно, сохраняя контекст и стиль оригинала.",
            _ => "Ты — полезный и дружелюбный голосовой ассистент. Отвечай кратко и по делу, так как твой ответ будет озвучиваться."
        };

        if (tools != null && tools.Count > 0)
        {
            systemInstruction += "\n\nТебе доступны внешние инструменты (MCP): чтение и редактирование файлов, выполнение команд, запуск программ." +
                                 " Если запрос пользователя требует действия на компьютере — вызывай инструменты, а не выдумывай результат." +
                                 " После получения результатов инструментов дай краткий итоговый ответ (его озвучат).";
        }

        // Формируем описание инструментов для модели (если MCP-серверы подключены).
        System.Collections.Generic.List<object>? toolsPayload = null;
        if (tools != null && tools.Count > 0 && toolExecutor != null)
        {
            toolsPayload = new System.Collections.Generic.List<object>();
            foreach (var t in tools)
            {
                JsonElement schema;
                try { using var sd = JsonDocument.Parse(string.IsNullOrWhiteSpace(t.InputSchemaJson) ? "{}" : t.InputSchemaJson); schema = sd.RootElement.Clone(); }
                catch { schema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}").RootElement.Clone(); }

                toolsPayload.Add(new
                {
                    type = "function",
                    function = new
                    {
                        name = $"{t.Server}__{t.Name}",
                        description = t.Description,
                        parameters = schema,
                    }
                });
            }
        }

        string url = "https://openrouter.ai/api/v1/chat/completions";

        var messages = new System.Collections.Generic.List<object>
        {
            new { role = "system", content = systemInstruction }
        };


        if (imageAttachment != null)
        {
            using var ms = new MemoryStream();
            imageAttachment.Save(ms, ImageFormat.Jpeg);
            string base64Image = Convert.ToBase64String(ms.ToArray());

            messages.Add(new
            {
                role = "user",
                content = new object[]
                {
                    new { type = "text", text = string.IsNullOrWhiteSpace(prompt) ? "Опиши это изображение" : prompt },
                    new { type = "image_url", image_url = new { url = $"data:image/jpeg;base64,{base64Image}" } }
                }
            });
        }
        else
        {
            messages.Add(new { role = "user", content = prompt });
        }

        for (int round = 0; ; round++)
        {
            var requestBody = new Dictionary<string, object?>
            {
                ["model"] = ModelId,
                ["max_tokens"] = 4000,
                ["messages"] = messages,
            };
            if (toolsPayload != null) requestBody["tools"] = toolsPayload;

            string jsonPayload = JsonSerializer.Serialize(requestBody);
            var request = new HttpRequestMessage(HttpMethod.Post, url);

            request.Headers.Add("Authorization", $"Bearer {apiKey}");
            request.Headers.Add("HTTP-Referer", "https://github.com/VoiceGeminiAssistant");
            request.Headers.Add("X-Title", "Voice Gemini Assistant");

            request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request);
            string responseString = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                return $"Ошибка OpenRouter ({response.StatusCode}): {responseString}";
            }

            using var doc = JsonDocument.Parse(responseString);
            var root = doc.RootElement;

            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return "Не удалось распарсить ответ от OpenRouter.";

            var message = choices[0].GetProperty("message");

            // Модель просит вызвать инструменты?
            JsonElement toolCalls = default;
            bool hasToolCalls = message.TryGetProperty("tool_calls", out toolCalls)
                                && toolCalls.ValueKind == JsonValueKind.Array
                                && toolCalls.GetArrayLength() > 0;
            bool wantsTools = toolsPayload != null && round < maxToolRounds && hasToolCalls;

            if (!wantsTools)
            {
                if (message.TryGetProperty("content", out var contentProp))
                {
                    var text = contentProp.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                return "Пустой ответ от модели.";
            }

            // Сохраняем assistant-сообщение с вызовами инструментов в историю.
            messages.Add(JsonSerializer.Deserialize<object>(message.GetRawText())!);

            foreach (var call in toolCalls.EnumerateArray())
            {
                string callId = call.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var fn = call.GetProperty("function");
                string fullName = fn.GetProperty("name").GetString() ?? "";
                string argsJson = fn.TryGetProperty("arguments", out var a) ? a.GetString() ?? "{}" : "{}";

                // Ищем инструмент: имя вида "server__tool".
                int sep = fullName.IndexOf("__", StringComparison.Ordinal);
                string serverName = sep >= 0 ? fullName.Substring(0, sep) : "";
                string pureName = sep >= 0 ? fullName.Substring(sep + 2) : fullName;
                var tool = tools.FirstOrDefault(t => t.Name == pureName && (serverName.Length == 0 || t.Server == serverName));

                string toolResult;
                if (tool == null)
                {
                    toolResult = $"Инструмент '{fullName}' не найден.";
                }
                else
                {
                    onLog?.Invoke($"🔧 {fullName}({Truncate(argsJson, 160)})");
                    try
                    {
                        var argsDict = JsonSerializer.Deserialize<Dictionary<string, object?>>(argsJson)
                                       ?? new Dictionary<string, object?>();
                        toolResult = await toolExecutor(tool, argsDict);
                    }
                    catch (Exception ex)
                    {
                        toolResult = $"[Ошибка выполнения инструмента] {ex.Message}";
                    }
                    onLog?.Invoke($"↩️ {Truncate(toolResult, 300)}");
                }

                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = callId,
                    content = toolResult,
                });
            }
        }
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s.Substring(0, max) + "…";

    public static Bitmap CaptureScreen()
    {
        Rectangle bounds = Screen.PrimaryScreen.Bounds;
        Bitmap bitmap = new Bitmap(bounds.Width, bounds.Height);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(Point.Empty, Point.Empty, bounds.Size);
        }
        return bitmap;
    }
}