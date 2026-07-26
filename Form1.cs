using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;
using Vosk;

namespace GeminiAssistant;

public partial class Form1 : Form
{
    private const string DefaultApiKey = "";
    
    private WaveInEvent? _waveIn;
    private Model? _voskModel;
    private VoskRecognizer? _voskRecognizer;
    private bool _isListening = false;

    private System.Threading.Timer? _silenceTimer;
    private string _accumulatedText = "";

    private Image? _attachedImage = null;
    private ComboBox modeComboBox = null!;
    private CheckBox screenCheckBox = null!;
    private Button attachImageButton = null!;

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
        apiKeyTextBox.Text = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? DefaultApiKey;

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
}

    private void LoadMicrophones()
    {
        micComboBox.Items.Clear();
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
            int selectedDeviceIndex = micComboBox.SelectedIndex;
            if (selectedDeviceIndex < 0) selectedDeviceIndex = 0;

            _accumulatedText = "";
            _waveIn = new WaveInEvent
            {
                DeviceNumber = selectedDeviceIndex,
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
        _silenceTimer?.Dispose();
        _silenceTimer = null;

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

        if (_voskRecognizer.AcceptWaveform(e.Buffer, e.BytesRecorded))
        {
            var resultJson = _voskRecognizer.Result();
            using var doc = JsonDocument.Parse(resultJson);
            if (doc.RootElement.TryGetProperty("text", out var textProp))
            {
                currentChunk = textProp.GetString() ?? "";
            }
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

        if (!string.IsNullOrWhiteSpace(currentChunk))
        {
            _accumulatedText = currentChunk;

            Invoke(() =>
            {
                questionTextBox.Text = _accumulatedText;
                statusLabel.Text = $"Слышу: {_accumulatedText} (жду 4 сек тишины...)";
            });

            
            _silenceTimer?.Dispose();
            _silenceTimer = new System.Threading.Timer(OnSilenceTimeout, null, 4000, Timeout.Infinite);
        }
    }

    private void OnSilenceTimeout(object? state)
    {
        Invoke(new Action(() =>
        {
            if (_isListening && !string.IsNullOrWhiteSpace(questionTextBox.Text))
            {
                StopListening();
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

        statusLabel.Text = "Статус: Отправка запроса в Gemini...";
        try
        {
            var answer = await AssistantLogic.AskGeminiAsync(prompt, apiKey, selectedMode, imageToSend);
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
                string url = $"https://translate.google.com/translate_tts?ie=UTF-8&q={Uri.EscapeDataString(cleanText)}&tl=ru&client=tw-ob";

                using var mediaReader = new MediaFoundationReader(url);
                using var waveOut = new WaveOutEvent();
                waveOut.Init(mediaReader);
                waveOut.Play();
                while (waveOut.PlaybackState == PlaybackState.Playing)
                {
                    Thread.Sleep(100);
                }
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
        _voskRecognizer?.Dispose();
        _voskModel?.Dispose();
        base.OnFormClosed(e);
    }
}