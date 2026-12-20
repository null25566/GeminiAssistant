namespace GeminiAssistant;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Режим встроенного MCP-сервера: этот же exe запускается как дочерний процесс
        // (см. McpClient / чекбокс «Инструменты ИИ») и общается через stdio JSON-RPC.
        if (args.Length > 0 && args[0] == "--mcp-server")
        {
            BuiltinMcpServer.Run();
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new Form1());
    }
}
