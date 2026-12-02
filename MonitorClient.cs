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

        public MonitorClient(BackupConfig cfg, string cicloAtual)
        {
            _cfg             = cfg.Monitor;
            _banco           = cfg.DbName;
            _ciclo           = cicloAtual;
            _intervalHoras   = cfg.IntervalHoras;
            _proximaExecucao = DateTime.Now.AddHours(cfg.IntervalHoras);
        }

        public void EnviarIniciado()  => Enviar("Iniciado", "Backup iniciado");
        public void EnviarOk(string msg)     => Enviar("OK",      msg);
        public void EnviarErro(string msg)   => Enviar("Erro",    msg);
        public void EnviarAlerta(string msg) => Enviar("Alerta",  msg);

        private void Enviar(string estado, string mensagem, string? tamanho = null)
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
                    req.Content = JsonContent.Create(new
                    {
                        cliente          = _cfg.Cliente,
                        banco            = _banco,
                        estado,
                        mensagem,
                        ciclo            = _ciclo,
                        tamanho          = tamanho ?? ObterTamanhoCiclo(),
                        intervalHoras    = _intervalHoras,
                        proximaExecucao  = _proximaExecucao,
                        alertaCiclo      = "OK",  // ao enviar, o ciclo acabou de rodar — está em dia
                                                  // o painel calcula Amarelo/Vermelho comparando
                                                  // proximaExecucao com DateTime.Now na requisição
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
                var pasta = Path.Combine(AppContext.BaseDirectory, _ciclo);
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
