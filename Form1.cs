using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;
using System.Speech.Synthesis;
using Vosk;

namespace GeminiAssistant;

public partial class Form1 : Form
{
    private const string DefaultApiKey = "";
    
    private WaveInEvent? _waveIn;
    private Model? _voskModel;
    private VoskRecognizer? _voskRecognizer;
    private bool _isListening = false;

    // Реальные индексы устройств записи (DeviceNumber), сопоставленные с позициями в micComboBox.
    // Нужны, чтобы подпись "1. Название" / "Микрофоны не найдены" не ломала выбор устройства.
    private readonly List<int> _micDeviceIndices = new();

    // Один переиспользуемый таймер вместо пересоздания: Dispose/создание из потока NAudio гонялись.
    private readonly System.Threading.Timer _silenceTimer;
    private readonly object _timerLock = new();
    private string _accumulatedText = "";

    private SpeechSynthesizer? _speechSynth;

    private Image? _attachedImage = null;
    private ComboBox modeComboBox = null!;
    private CheckBox screenCheckBox = null!;
    private Button attachImageButton = null!;
    private CheckBox toolsCheckBox = null!;

    // Подключённые MCP-серверы (встроенный + внешние из mcp.json).
    private readonly List<McpClient> _mcpClients = new();
    private bool _mcpInitialized = false;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int HOTKEY_ID = 9000;
    private const int VK_F10 = 0x79; 

    public Form1()
    {
        InitializeComponent();
        EnsureCustomControlsExist(); 

        _silenceTimer = new System.Threading.Timer(OnSilenceTimeout, null, Timeout.Infinite, Timeout.Infinite);

        try
    {
        var assembly = System.Reflection.Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("GeminiAssistant.app.ico");
        if (stream != null)
        {
            this.Icon = new Icon(stream);
        }
    }
    catch
    {
        
    }
        // Ключ от OpenRouter: сначала переменная окружения, иначе значение по умолчанию.
        apiKeyTextBox.Text = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY")
                             ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY") // обратная совместимость
                             ?? DefaultApiKey;

        LoadMicrophones();
        InitVoskModel();

        RegisterHotKey(this.Handle, HOTKEY_ID, 0, VK_F10);
    }

    private void EnsureCustomControlsExist()
{
    var foundModeCombo = this.Controls.Find("modeComboBox", true);
    if (foundModeCombo.Length > 0 && foundModeCombo[0] is ComboBox cb)
    {
        modeComboBox = cb;
    }
    else
    {
        modeComboBox = new ComboBox
        {
            Name = "modeComboBox",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(12, 80), 
            Size = new Size(150, 23)
        };
        modeComboBox.Items.AddRange(new object[] { "Обычный", "Обучение", "Программирование", "Перевод" });
        modeComboBox.SelectedIndex = 0;
        this.Controls.Add(modeComboBox);
    }

    var foundScreenCheck = this.Controls.Find("screenCheckBox", true);
    if (foundScreenCheck.Length > 0 && foundScreenCheck[0] is CheckBox chk)
    {
        screenCheckBox = chk;
    }
    else
    {
        screenCheckBox = new CheckBox
        {
            Name = "screenCheckBox",
            Text = "Показать экран",
            AutoSize = true,
            ForeColor = Color.White,
            Location = new Point(175, 82)
        };
        this.Controls.Add(screenCheckBox);
    }

    var foundAttachBtn = this.Controls.Find("attachImageButton", true);
    if (foundAttachBtn.Length > 0 && foundAttachBtn[0] is Button btn)
    {
        attachImageButton = btn;
    }
    else
    {
        attachImageButton = new Button
        {
            Name = "attachImageButton",
            Text = "🖼️ Фото",
            Location = new Point(295, 79),
            Size = new Size(75, 25)
        };
        attachImageButton.Click += AttachImageButton_Click;
        this.Controls.Add(attachImageButton);
    }

    var foundToolsCheck = this.Controls.Find("toolsCheckBox", true);
    if (foundToolsCheck.Length > 0 && foundToolsCheck[0] is CheckBox tchk)
    {
        toolsCheckBox = tchk;
    }
    else
    {
        toolsCheckBox = new CheckBox
        {
            Name = "toolsCheckBox",
            Text = "🛠 Инструменты ИИ (MCP)",
            AutoSize = true,
            ForeColor = Color.White,
            Location = new Point(385, 82),
        };
        this.Controls.Add(toolsCheckBox);
    }
}

    /// <summary>
    /// Ленько запускает MCP-серверы при первом включении чекбокса «Инструменты ИИ»:
    /// 1) встроенный сервер (этот же exe с флагом --mcp-server) — файлы/команды/программы;
    /// 2) внешние серверы из mcp.json рядом с exe: { "name": { "command": "...", "arguments": "..." } }.
    /// </summary>
    private async Task EnsureMcpInitializedAsync()
    {
        if (_mcpInitialized) return;
        _mcpInitialized = true;

        try
        {
            // Встроенный сервер
            string exePath = Environment.ProcessPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GeminiAssistant.exe");
            var builtin = McpClient.Launch("tools", exePath, "--mcp-server");
            await builtin.InitializeAsync();
            _mcpClients.Add(builtin);
            AppendLine($"[MCP] Сервер 'tools': {builtin.Tools.Count} инструментов");
        }
        catch (Exception ex)
        {
            AppendLine($"[MCP] Не удалось запустить встроенный сервер: {ex.Message}");
        }

        // Внешние серверы из mcp.json
        try
        {
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp.json");
            if (File.Exists(configPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                if (doc.RootElement.TryGetProperty("mcpServers", out var servers))
                {
                    foreach (var server in servers.EnumerateObject())
                    {
                        try
                        {
                            string command = server.Value.TryGetProperty("command", out var c) ? c.GetString() ?? "" : "";
                            string args = "";
                            if (server.Value.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array)
                                args = string.Join(" ", a.EnumerateArray().Select(x => $"\"{x.GetString()}\""));

                            if (string.IsNullOrWhiteSpace(command)) continue;

                            var client = McpClient.Launch(SanitizeName(server.Name), command, args);
                            await client.InitializeAsync();
                            _mcpClients.Add(client);
                            AppendLine($"[MCP] Сервер '{server.Name}': {client.Tools.Count} инструментов");
                        }
                        catch (Exception exServer)
                        {
                            AppendLine($"[MCP] Сервер '{server.Name}' не запустился: {exServer.Message}");
                        }
                    }
                }
            }
        }
        catch (Exception exCfg)
        {
            AppendLine($"[MCP] Ошибка чтения mcp.json: {exCfg.Message}");
        }
    }

    private static string SanitizeName(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        return sb.ToString();
    }

    private IReadOnlyList<McpTool> AllMcpTools()
    {
        var list = new List<McpTool>();
        foreach (var c in _mcpClients) list.AddRange(c.Tools);
        return list;
    }

    private async Task<string> ExecuteMcpToolAsync(McpTool tool, Dictionary<string, object?> arguments)
    {
        var client = _mcpClients.FirstOrDefault(c => c.ServerName == tool.Server);
        if (client == null) return $"[Ошибка] MCP-сервер '{tool.Server}' не подключён.";
        return await client.CallToolAsync(tool.Name, arguments);
    }

    private void LoadMicrophones()
    {
        micComboBox.Items.Clear();
        _micDeviceIndices.Clear();
        int deviceCount = WaveIn.DeviceCount;

        if (deviceCount == 0)
        {
            micComboBox.Items.Add("Микрофоны не найдены");
            micComboBox.SelectedIndex = 0;
            return;
        }

        for (int i = 0; i < deviceCount; i++)
        {
            var capabilities = WaveIn.GetCapabilities(i);
            micComboBox.Items.Add($"{i + 1}. {capabilities.ProductName}");
            _micDeviceIndices.Add(i); // подпись "1. ..." -> реальный DeviceNumber 0
        }

        micComboBox.SelectedIndex = 0;
    }

    private void InitVoskModel()
    {
        try
        {
            string exePath = AppDomain.CurrentDomain.BaseDirectory;
            string modelPath = Path.Combine(exePath, "model");

            if (!Directory.Exists(modelPath))
            {
                statusLabel.Text = $"Ошибка: Не найдена папка 'model' в {modelPath}";
                return;
            }

            Vosk.Vosk.SetLogLevel(-1);
            _voskModel = new Model(modelPath);
            _voskRecognizer = new VoskRecognizer(_voskModel, 16000.0f);

            statusLabel.Text = "Статус: Движок Vosk ГОТОВ к работе!";
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Ошибка загрузки Vosk: {ex.Message}";
        }
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_HOTKEY = 0x0312;
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
        {
            if (!_isListening)
                StartListening();
            else
                StopListening();
        }
        base.WndProc(ref m);
    }

    private void ListenButton_Click(object sender, EventArgs e)
    {
        if (_voskRecognizer == null)
        {
            MessageBox.Show("Vosk не инициализирован! Проверьте папку 'model'.", "Ошибка");
            return;
        }

        if (!_isListening)
        {
            StartListening();
        }
        else
        {
            StopListening();
        }
    }

    private void StartListening()
    {
        try
        {
            // Берём реальный DeviceNumber по позиции в списке, а не сам SelectedIndex.
            int selectedIndex = micComboBox.SelectedIndex;
            if (selectedIndex < 0 || selectedIndex >= _micDeviceIndices.Count)
            {
                MessageBox.Show("Микрофон не выбран или не найден.", "Ошибка");
                return;
            }
            int deviceNumber = _micDeviceIndices[selectedIndex];

            lock (_timerLock)
            {
                _silenceTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }

            _accumulatedText = "";
            _waveIn = new WaveInEvent
            {
                DeviceNumber = deviceNumber,
                WaveFormat = new WaveFormat(16000, 16, 1)
            };

            _waveIn.DataAvailable += WaveIn_DataAvailable;
            _waveIn.StartRecording();

            _isListening = true;
            listenButton.Text = "🛑 Стоп";
            listenButton.BackColor = System.Drawing.Color.FromArgb(200, 50, 50);
            sendButton.Enabled = false;

            statusLabel.Text = "Статус: Слушаю... (ждет 4 сек тишины или F10)";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка запуска микрофона: {ex.Message}");
        }
    }

    private void StopListening()
    {
        lock (_timerLock)
        {
            _silenceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        if (_waveIn != null)
        {
            _waveIn.StopRecording();
            _waveIn.DataAvailable -= WaveIn_DataAvailable;
            _waveIn.Dispose();
            _waveIn = null;
        }

        _isListening = false;
        listenButton.Text = "🎤 Слушать";
        listenButton.BackColor = System.Drawing.Color.FromArgb(45, 110, 210);
        sendButton.Enabled = true;

        statusLabel.Text = "Статус: Остановлено";
    }

    private void WaveIn_DataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_voskRecognizer == null) return;

        string currentChunk = "";
        bool isFinal = false;

        if (_voskRecognizer.AcceptWaveform(e.Buffer, e.BytesRecorded))
        {
            var resultJson = _voskRecognizer.Result();
            using var doc = JsonDocument.Parse(resultJson);
            if (doc.RootElement.TryGetProperty("text", out var textProp))
            {
                currentChunk = textProp.GetString() ?? "";
            }
            isFinal = true;
        }
        else
        {
            var partialJson = _voskRecognizer.PartialResult();
            using var doc = JsonDocument.Parse(partialJson);
            if (doc.RootElement.TryGetProperty("partial", out var partialProp))
            {
                currentChunk = partialProp.GetString() ?? "";
            }
        }

        // Показываем уже сказанное + текущий (возможно частичный) результат,
        // чтобы длинные фразы из нескольких финальных сегментов не терялись.
        string displayText = _accumulatedText.Length > 0
            ? $"{_accumulatedText} {currentChunk}".Trim()
            : currentChunk;

        if (isFinal && !string.IsNullOrWhiteSpace(currentChunk))
        {
            _accumulatedText = string.IsNullOrWhiteSpace(_accumulatedText)
                ? currentChunk
                : $"{_accumulatedText} {currentChunk}".Trim();
        }

        if (!string.IsNullOrWhiteSpace(displayText))
        {
            Invoke(() =>
            {
                questionTextBox.Text = displayText;
                statusLabel.Text = $"Слышу: {displayText} (жду 4 сек тишины...)";
            });

            // Перезаряжаем единственный таймер вместо Dispose/создания — без гонок.
            lock (_timerLock)
            {
                _silenceTimer.Change(4000, Timeout.Infinite);
            }
        }
    }

    private void OnSilenceTimeout(object? state)
    {
        Invoke(new Action(() =>
        {
            if (_isListening && !string.IsNullOrWhiteSpace(questionTextBox.Text))
            {
                StopListening();
                // Текст в questionTextBox уже содержит накопленную диктовку — сбрасывать _accumulatedText нельзя.
                _ = HandleSendAsync();
            }
        }));
    }

    private async void SendButton_Click(object sender, EventArgs e)
    {
        if (_isListening) return;
        await HandleSendAsync();
    }

    private void ClearButton_Click(object sender, EventArgs e)
    {
        outputTextBox.Clear();
    }

    private void QuestionTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            _ = HandleSendAsync();
        }
    }

    private void AttachImageButton_Click(object? sender, EventArgs e)
    {
        using var ofd = new OpenFileDialog
        {
            Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.webp",
            Title = "Выберите изображение для отправки"
        };

        if (ofd.ShowDialog() == DialogResult.OK)
        {
            try
            {
                _attachedImage?.Dispose();
                _attachedImage = Image.FromFile(ofd.FileName);
                statusLabel.Text = $"Картинка прикреплена: {Path.GetFileName(ofd.FileName)}";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка открытия файла: {ex.Message}");
            }
        }
    }

    private async Task HandleSendAsync()
    {
        var prompt = questionTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(prompt) && _attachedImage == null && !screenCheckBox.Checked) return;

        AppendLine($"Вы: {prompt}");
        questionTextBox.Clear();

        
        if (AssistantLogic.TryHandleLocalCommand(prompt, AppendLine, OpenProgram))
        {
            statusLabel.Text = "Статус: Команда выполнена";
            SpeakText("Команда выполнена");
            return;
        }

        
        if (prompt.ToLower().StartsWith("нарисуй") || prompt.ToLower().StartsWith("сгенерируй картинку"))
        {
            AppendLine("ИИ: Функция генерации изображений подготавливается...");
            SpeakText("Функция генерации изображений подготавливается");
            return;
        }

        var apiKey = apiKeyTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            AppendLine("Введите API Key.");
            return;
        }

        
        AssistantLogic.AssistantMode selectedMode = modeComboBox.SelectedIndex switch
        {
            1 => AssistantLogic.AssistantMode.Teacher,    
            2 => AssistantLogic.AssistantMode.Coder,      
            3 => AssistantLogic.AssistantMode.Translator, 
            _ => AssistantLogic.AssistantMode.General
        };

        
        Image? imageToSend = _attachedImage;
        if (screenCheckBox.Checked)
        {
            statusLabel.Text = "Делаю скриншот экрана...";
            imageToSend = AssistantLogic.CaptureScreen();
        }

        // Инструменты ИИ (MCP): включаются чекбоксом, серверы стартуют ленько при первом запросе.
        IReadOnlyList<McpTool>? mcpTools = null;
        Func<McpTool, Dictionary<string, object?>, Task<string>>? mcpExecutor = null;
        if (toolsCheckBox != null && toolsCheckBox.Checked)
        {
            statusLabel.Text = "Подключаю MCP-инструменты...";
            await EnsureMcpInitializedAsync();
            var allTools = AllMcpTools();
            if (allTools.Count > 0)
            {
                mcpTools = allTools;
                mcpExecutor = ExecuteMcpToolAsync;
                AppendLine($"[MCP] Активно инструментов: {allTools.Count}");
            }
        }

        statusLabel.Text = "Статус: Отправка запроса в Gemini...";
        try
        {
            var answer = await AssistantLogic.AskGeminiAsync(
                prompt, apiKey, selectedMode, imageToSend,
                mcpTools, mcpExecutor,
                onLog: t => Invoke(() => AppendLine(t)));
            AppendLine($"ИИ: {answer}");
            statusLabel.Text = "Статус: Ответ получен";
            
            SpeakText(answer);
        }
        catch (Exception ex)
        {
            AppendLine($"[ОШИБКА]: {ex.Message}");
            statusLabel.Text = "Статус: Ошибка запроса";
        }
        finally
        {
            // Освобождаем отправленное изображение (скриншот или прикреплённое фото).
            if (!ReferenceEquals(imageToSend, _attachedImage))
            {
                imageToSend?.Dispose();
            }
            _attachedImage?.Dispose();
            _attachedImage = null;
        }
    }

    
    private void SpeakText(string text)
    {
        Task.Run(() =>
        {
            try
            {
                string cleanText = text.Replace("*", "").Replace("#", "").Replace("`", "");
                if (string.IsNullOrWhiteSpace(cleanText)) return;

                // System.Speech — полностью оффлайн и стабильно:
                // никаких неофициальных Google TTS URL и обрезки длинных ответов.
                if (_speechSynth == null)
                {
                    _speechSynth = new SpeechSynthesizer();
                    _speechSynth.SetOutputToDefaultAudioDevice();
                }

                _speechSynth.Rate = 0;
                _speechSynth.Volume = 100;

                // Обрезаем по границам предложений, если ответ очень длинный,
                // чтобы озвучка не тянулась бесконечно.
                const int maxSpeakLength = 600;
                if (cleanText.Length > maxSpeakLength)
                {
                    int cut = cleanText.LastIndexOfAny(new[] { '.', '!', '?', '\n' }, maxSpeakLength);
                    cleanText = cut > 0 ? cleanText.Substring(0, cut + 1) : cleanText.Substring(0, maxSpeakLength);
                }

                _speechSynth.Speak(cleanText);
            }
            catch {}
        });
    }

    private void AppendLine(string text)
    {
        outputTextBox.AppendText(text + Environment.NewLine);
        outputTextBox.SelectionStart = outputTextBox.Text.Length;
        outputTextBox.ScrollToCaret();
    }

    private bool OpenProgram(string appName)
    {
        var normalized = appName.ToLowerInvariant().Trim();

        if (normalized is "vscode" or "code" or "код" or "визуал код" or "вс код")
        {
            string userCodePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Microsoft VS Code", "Code.exe"
            );
            string systemCodePath = @"C:\Program Files\Microsoft VS Code\Code.exe";
            string targetExe = File.Exists(userCodePath) ? userCodePath :
                              File.Exists(systemCodePath) ? systemCodePath : "code";

            try { Process.Start(new ProcessStartInfo { FileName = targetExe, UseShellExecute = true }); return true; } catch { }
        }

        var target = normalized switch
        {
            "discord" or "дискорд" or "дс" or "дискомфорт" or "иди" or "иди нахуй" => "discord://",
            "chrome" or "google chrome" or "хром" => "chrome.exe",
            "notepad" or "блокнот" => "notepad.exe",
            "cmd" or "командная строка" or "терминал" => "cmd.exe",
            "calc" or "калькулятор" => "calc.exe",
            "telegram" or "телеграм" or "телега" or "tg" => "tg://",
            "steam" or "стим" => "steam://",
            _ => appName
        };

        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        UnregisterHotKey(this.Handle, HOTKEY_ID); 

        StopListening();
        _silenceTimer.Dispose();
        // Останавливаем все MCP-серверы (дочерние процессы).
        foreach (var client in _mcpClients)
        {
            try { client.Dispose(); } catch { }
        }
        _mcpClients.Clear();
        _attachedImage?.Dispose();
        _speechSynth?.Dispose();
        _voskRecognizer?.Dispose();
        _voskModel?.Dispose();
        base.OnFormClosed(e);
    }
}