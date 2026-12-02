using System.Text.Json;

namespace SqlBackup
{
    /// <summary>
    /// Escreve ultimo_status.json na PastaBase após cada execução.
    /// O SqlBackupTray.exe lê esse arquivo a cada 30s para atualizar o ícone.
    ///
    /// Formato:
    /// {
    ///   "Estado":          "OK" | "Rodando" | "Erro" | "Alerta",
    ///   "Mensagem":        "Incremental concluído — food",
    ///   "Banco":           "food",
    ///   "Atualizado":      "2026-02-25T21:30:00",
    ///   "ProximaExecucao": "2026-02-25T23:30:00",
    ///   "IntervalHoras":   2,
    ///   "LogPath":         "C:\\Infototal\\Backup\\logs",
    ///   "PastaBase":       "C:\\Infototal\\Backup"
    /// }
    ///
    /// ProximaExecucao = Atualizado + IntervalHoras.
    /// O Tray usa esses campos para calcular atraso de ciclo independentemente
    /// do valor hardcoded — amarelo em +30min, vermelho em +60min.
    /// </summary>
    public class StatusWriter
    {
        private readonly string _pastaBase;
        private readonly string _logPath;
        private readonly string _banco;
        private readonly string _arquivo;
        private readonly int    _intervalHoras;

        public StatusWriter(BackupConfig cfg)
        {
            _pastaBase     = cfg.PastaBase;
            _logPath       = cfg.PastaLogs;
            _banco         = cfg.DbName;
            _arquivo       = Path.Combine(cfg.PastaBase, "ultimo_status.json");
            _intervalHoras = cfg.IntervalHoras;
        }

        public void Rodando()                          => Escrever("Rodando", $"Executando backup — {_banco}", "Simple", "Rodando");
        public void Ok(string msg)                     => Escrever("OK",      msg, _estrategia, _tipoOp);
        public void Erro(string msg)                   => Escrever("Erro",    msg, _estrategia, _tipoOp);
        public void Alerta(string msg)                 => Escrever("Alerta",  msg, _estrategia, _tipoOp);
        public void DefinirContexto(string est, string tipo) { _estrategia = est; _tipoOp = tipo; }

        private string _estrategia = "Simple";
        private string _tipoOp     = "Diferencial";

        private void Escrever(string estado, string mensagem, string estrategia, string tipoOp)
        {
            try
            {
                Directory.CreateDirectory(_pastaBase);

                var agora          = DateTime.Now;
                var proximaExecucao = agora.AddHours(_intervalHoras);

                var status = new
                {
                    Estado          = estado,
                    Mensagem        = mensagem,
                    Banco           = _banco,
                    Atualizado      = agora,
                    ProximaExecucao = proximaExecucao,
                    IntervalHoras   = _intervalHoras,
                    Estrategia      = estrategia,
                    TipoOperacao    = tipoOp,
                    LogPath         = _logPath,
                    PastaBase       = _pastaBase,
                };

                var json = JsonSerializer.Serialize(status, new JsonSerializerOptions
                {
                    WriteIndented = true
                });

                // Escrita atômica: grava em .tmp e renomeia — evita leitura parcial pelo Tray
                var tmp = _arquivo + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _arquivo, overwrite: true);
            }
            catch { /* não deixa o backup falhar por causa do status */ }
        }
    }
}
