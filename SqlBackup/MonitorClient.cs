using System.Net.Http.Json;

namespace SqlBackup
{
    /// <summary>
    /// Envia eventos para o painel de monitoramento remoto (Render.com).
    /// Configurado via appsettings.json:
    ///   "Monitor": {
    ///     "Url":      "https://sqlbackup-monitor.onrender.com",
    ///     "ApiKey":   "sua-chave-aqui",
    ///     "Cliente":  "Cliente ABC",
    ///     "Ativo":    true
    ///   }
    /// Falha silenciosa — nunca interrompe o backup por erro de rede.
    /// </summary>
    public class MonitorClient
    {
        private static readonly HttpClient _http = new()
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        private readonly MonitorConfig _cfg;
        private readonly string        _banco;
        private readonly string        _ciclo;
        private readonly int           _intervalHoras;
        private readonly DateTime      _proximaExecucao;
        private readonly string        _pastaBase;

        public MonitorClient(BackupConfig cfg, string cicloAtual)
        {
            _cfg             = cfg.Monitor;
            _banco           = cfg.DbName;
            _ciclo           = cicloAtual;
            _intervalHoras   = cfg.IntervalHoras;
            _proximaExecucao = DateTime.Now.AddHours(cfg.IntervalHoras);
            _pastaBase       = cfg.PastaBase;
        }

        public void EnviarIniciado()                                           => Enviar("Iniciado", "Backup iniciado");
        public void EnviarOk(string msg)                                       => Enviar("OK",      msg);
        public void EnviarErro(string msg)                                     => Enviar("Erro",    msg);
        public void EnviarAlerta(string msg)                                   => Enviar("Alerta",  msg);
        public void EnviarOk(string msg, string est, string tipo)              => Enviar("OK",      msg, estrategia: est, tipoOp: tipo);
        public void EnviarErro(string msg, string est, string tipo)            => Enviar("Erro",    msg, estrategia: est, tipoOp: tipo);
        public void EnviarAlerta(string msg, string est, string tipo)          => Enviar("Alerta",  msg, estrategia: est, tipoOp: tipo);

        private void Enviar(string estado, string mensagem, string? tamanho = null,
            string estrategia = "Simple", string tipoOp = "Diferencial")
        {
            if (!_cfg.Ativo || string.IsNullOrWhiteSpace(_cfg.Url)) return;

            // Fire-and-forget — não bloqueia o backup
            Task.Run(async () =>
            {
                try
                {
                    var url = _cfg.Url.TrimEnd('/') + "/evento";

                    using var req = new HttpRequestMessage(HttpMethod.Post, url);
                    req.Headers.Add("X-Api-Key", _cfg.ApiKey);
                    // PascalCase garante correspondência exata com os parâmetros do
                    // record EventoMonitor no monitor, independente de a deserialização
                    // JSON ser ou não case-insensitive no Render.
                    req.Content = JsonContent.Create(new
                    {
                        Cliente          = _cfg.Cliente,
                        Banco            = _banco,
                        Estado           = estado,
                        Mensagem         = mensagem,
                        Ciclo            = _ciclo,
                        Tamanho          = tamanho ?? ObterTamanhoCiclo(),
                        IntervalHoras    = _intervalHoras,
                        ProximaExecucao  = _proximaExecucao,
                        AlertaCiclo      = "OK",
                        Estrategia       = estrategia,
                        TipoOperacao     = tipoOp,
                    });

                    var resp = await _http.SendAsync(req);
                    if (!resp.IsSuccessStatusCode)
                        Logger.Warn($"[Monitor] HTTP {(int)resp.StatusCode} ao enviar evento.");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Monitor] Falha ao enviar evento: {ex.Message}");
                }
            });
        }

        /// <summary>Calcula tamanho total dos .bak na pasta do ciclo atual.</summary>
        private string? ObterTamanhoCiclo()
        {
            try
            {
                var pasta = Path.Combine(_pastaBase, $"ciclo_{_ciclo}");
                if (!Directory.Exists(pasta)) return null;

                var bytes = Directory.GetFiles(pasta, "*.bak")
                    .Sum(f => new FileInfo(f).Length);
                return FormatarTamanho(bytes);
            }
            catch { return null; }
        }

        private static string FormatarTamanho(long bytes)
        {
            if (bytes >= 1_073_741_824) return $"{bytes / 1_073_741_824.0:F1} GB";
            if (bytes >= 1_048_576)     return $"{bytes / 1_048_576.0:F1} MB";
            return $"{bytes / 1024.0:F1} KB";
        }
    }

    public class MonitorConfig
    {
        public bool   Ativo   { get; set; } = false;
        public string Url     { get; set; } = "";
        public string ApiKey  { get; set; } = "";
        public string Cliente { get; set; } = "Cliente";
    }
}