namespace GeminiAssistant;

partial class Form1
{
    private System.ComponentModel.IContainer components = null;

    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code
    private void InitializeComponent()
    {
        this.components = new System.ComponentModel.Container();
        this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
        this.ClientSize = new System.Drawing.Size(880, 600);
        this.Text = "Voice Gemini Assistant";
        this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
        this.BackColor = System.Drawing.Color.FromArgb(24, 24, 28); 
        this.ForeColor = System.Drawing.Color.White;

        var headerLabel = new System.Windows.Forms.Label
        {
            Text = "🎙️ Голосовой ИИ Помощник",
            AutoSize = true,
            Font = new System.Drawing.Font("Segoe UI", 16, System.Drawing.FontStyle.Bold),
            ForeColor = System.Drawing.Color.FromArgb(138, 180, 248),
            Location = new System.Drawing.Point(20, 15)
        };

        var micLabel = new System.Windows.Forms.Label
        {
            Text = "Микрофон:",
            AutoSize = true,
            Font = new System.Drawing.Font("Segoe UI", 9, System.Drawing.FontStyle.Regular),
            ForeColor = System.Drawing.Color.Gray,
            Location = new System.Drawing.Point(20, 62)
        };

        micComboBox = new System.Windows.Forms.ComboBox
        {
            Location = new System.Drawing.Point(95, 58),
            Width = 320,
            DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
            BackColor = System.Drawing.Color.FromArgb(38, 38, 45),
            ForeColor = System.Drawing.Color.White,
            FlatStyle = System.Windows.Forms.FlatStyle.Flat
        };

        listenButton = new System.Windows.Forms.Button
        {
            Text = "🎤 Слушать",
            Location = new System.Drawing.Point(425, 56),
            Width = 110,
            Height = 30,
            BackColor = System.Drawing.Color.FromArgb(45, 110, 210),
            ForeColor = System.Drawing.Color.White,
            FlatStyle = System.Windows.Forms.FlatStyle.Flat
        };
        listenButton.FlatAppearance.BorderSize = 0;

        questionTextBox = new System.Windows.Forms.TextBox
        {
            Location = new System.Drawing.Point(20, 100),
            Width = 620,
            Height = 30,
            PlaceholderText = "Задайте вопрос или используйте голос...",
            BackColor = System.Drawing.Color.FromArgb(38, 38, 45),
            ForeColor = System.Drawing.Color.White,
            BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle
        };

        sendButton = new System.Windows.Forms.Button
        {
            Text = "Отправить",
            Location = new System.Drawing.Point(650, 99),
            Width = 100,
            Height = 28,
            BackColor = System.Drawing.Color.FromArgb(50, 50, 60),
            ForeColor = System.Drawing.Color.White,
            FlatStyle = System.Windows.Forms.FlatStyle.Flat
        };
        sendButton.FlatAppearance.BorderSize = 0;

        clearButton = new System.Windows.Forms.Button
        {
            Text = "Очистить",
            Location = new System.Drawing.Point(760, 99),
            Width = 90,
            Height = 28,
            BackColor = System.Drawing.Color.FromArgb(50, 50, 60),
            ForeColor = System.Drawing.Color.White,
            FlatStyle = System.Windows.Forms.FlatStyle.Flat
        };
        clearButton.FlatAppearance.BorderSize = 0;

        apiKeyLabel = new System.Windows.Forms.Label
        {
            Text = "OpenRouter API Key:",
            AutoSize = true,
            ForeColor = System.Drawing.Color.Gray,
            Location = new System.Drawing.Point(20, 142)
        };

        apiKeyTextBox = new System.Windows.Forms.TextBox
        {
            Location = new System.Drawing.Point(150, 139),
            Width = 700,
            UseSystemPasswordChar = true,
            BackColor = System.Drawing.Color.FromArgb(38, 38, 45),
            ForeColor = System.Drawing.Color.White,
            BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle
        };

        outputTextBox = new System.Windows.Forms.TextBox
        {
            Multiline = true,
            ScrollBars = System.Windows.Forms.ScrollBars.Vertical,
            Location = new System.Drawing.Point(20, 175),
            Width = 830,
            Height = 350,
            ReadOnly = true,
            BackColor = System.Drawing.Color.FromArgb(30, 30, 36),
            ForeColor = System.Drawing.Color.FromArgb(220, 220, 225),
            BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle,
            Font = new System.Drawing.Font("Consolas", 10)
        };

        statusLabel = new System.Windows.Forms.Label
        {
            Text = "Статус: Ожидание",
            AutoSize = true,
            ForeColor = System.Drawing.Color.LightGreen,
            Location = new System.Drawing.Point(20, 540)
        };

        this.Controls.Add(headerLabel);
        this.Controls.Add(micLabel);
        this.Controls.Add(micComboBox);
        this.Controls.Add(listenButton);
        this.Controls.Add(questionTextBox);
        this.Controls.Add(sendButton);
        this.Controls.Add(clearButton);
        this.Controls.Add(apiKeyLabel);
        this.Controls.Add(apiKeyTextBox);
        this.Controls.Add(outputTextBox);
        this.Controls.Add(statusLabel);

        sendButton.Click += new System.EventHandler(this.SendButton_Click);
        clearButton.Click += new System.EventHandler(this.ClearButton_Click);
        listenButton.Click += new System.EventHandler(this.ListenButton_Click);
        //micComboBox.SelectedIndexChanged += new System.EventHandler(this.MicComboBox_SelectedIndexChanged);
        questionTextBox.KeyDown += new System.Windows.Forms.KeyEventHandler(this.QuestionTextBox_KeyDown);
    }

    private System.Windows.Forms.TextBox questionTextBox = null!;
    private System.Windows.Forms.TextBox apiKeyTextBox = null!;
    private System.Windows.Forms.TextBox outputTextBox = null!;
    private System.Windows.Forms.Label apiKeyLabel = null!;
    private System.Windows.Forms.Label statusLabel = null!;
    private System.Windows.Forms.Button sendButton = null!;
    private System.Windows.Forms.Button clearButton = null!;
    private System.Windows.Forms.Button listenButton = null!;
    private System.Windows.Forms.ComboBox micComboBox = null!;
    #endregion
}