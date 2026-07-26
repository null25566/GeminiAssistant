using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GeminiAssistant;

public static class AssistantLogic
{
    private static readonly HttpClient _httpClient = new HttpClient();

    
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
        Image? imageAttachment = null)
    {
        string systemInstruction = mode switch
        {
            AssistantMode.Teacher => "Ты — терпеливый преподаватель. Объясняй всё максимально понятно, с примерами и без лишней сложной терминологии.",
            AssistantMode.Coder => "Ты — Senior Developer. Отвечай лаконично, приводи чистый код C#/Python/C++ и объясняй ключевые моменты.",
            AssistantMode.Translator => "Ты — профессиональный переводчик. Переводи текст точно, сохраняя контекст и стиль оригинала.",
            _ => "Ты — полезный и дружелюбный голосовой ассистент. Отвечай кратко и по делу, так как твой ответ будет озвучиваться."
        };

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

        var requestBody = new
        {
            model = "google/gemini-3.5-flash-lite", 
            max_tokens = 4000,
            messages = messages
        };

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

        
        if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
        {
            var message = choices[0].GetProperty("message");
            if (message.TryGetProperty("content", out var contentProp))
            {
                return contentProp.GetString() ?? "Пустой ответ от модели.";
            }
        }

        return "Не удалось распарсить ответ от OpenRouter.";
    }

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