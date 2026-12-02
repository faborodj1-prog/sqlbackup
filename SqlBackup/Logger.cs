namespace SqlBackup
{
    public static class Logger
    {
        private static string? _logFile;

        public static void Init(string pastaLogs)
        {
            Directory.CreateDirectory(pastaLogs);
            _logFile = Path.Combine(pastaLogs, $"backup_{DateTime.Now:yyyyMMdd}.log");
        }

        public static void Info(string msg)  => Gravar("[INFO]   ", msg, ConsoleColor.Cyan);
        public static void Ok(string msg)    => Gravar("[OK]     ", msg, ConsoleColor.Green);
        public static void Warn(string msg)  => Gravar("[AVISO]  ", msg, ConsoleColor.Yellow);
        public static void Error(string msg) => Gravar("[ERRO]   ", msg, ConsoleColor.Red);
        public static void Alert(string msg) => Gravar("[ALERTA] ", msg, ConsoleColor.Magenta);
        public static void Sep()             => Gravar("", new string('-', 60), ConsoleColor.DarkGray);

        private static void Gravar(string prefixo, string msg, ConsoleColor cor)
        {
            var linha = $"{DateTime.Now:dd/MM/yyyy HH:mm:ss} {prefixo}{msg}";

            var anterior = Console.ForegroundColor;
            Console.ForegroundColor = cor;
            Console.WriteLine(linha);
            Console.ForegroundColor = anterior;

            if (_logFile != null)
                try { File.AppendAllText(_logFile, linha + Environment.NewLine); }
                catch { /* não bloqueia o backup por falha de log */ }
        }
    }
}
