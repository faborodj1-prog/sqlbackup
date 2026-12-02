namespace SqlBackupTray
{
    /// <summary>
    /// Espelho do DTO escrito pelo SqlBackup.exe em ultimo_status.json.
    ///
    /// AlertaCiclo — calculado pelo Tray, nunca vem do JSON:
    ///   "OK"       → dentro do prazo
    ///   "Amarelo"  → passou ProximaExecucao + 30min
    ///   "Vermelho" → passou ProximaExecucao + 60min (= IntervalHoras completo)
    /// </summary>
    public class UltimoStatus
    {
        public string   Estado          { get; set; } = "Aguardando"; // OK | Rodando | Erro | Alerta
        public string   Mensagem        { get; set; } = "";
        public string   Banco           { get; set; } = "";
        public DateTime Atualizado      { get; set; } = DateTime.MinValue;
        public DateTime ProximaExecucao { get; set; } = DateTime.MinValue;
        public int      IntervalHoras   { get; set; } = 2;
        public string   Estrategia      { get; set; } = "Simple";      // "Simple" | "Full"
        public string   TipoOperacao    { get; set; } = "Diferencial"; // "Diferencial" | "Log" | "Full" | "Diferencial (âncora)"
        public string   LogPath         { get; set; } = "";
        public string   PastaBase       { get; set; } = "";

        // ── Calculado pelo Tray — não vem do JSON ────────────────────
        public string AlertaCiclo
        {
            get
            {
                if (ProximaExecucao == DateTime.MinValue) return "OK";
                var atraso = DateTime.Now - ProximaExecucao;
                if (atraso.TotalMinutes >= 60) return "Vermelho";
                if (atraso.TotalMinutes >= 30) return "Amarelo";
                return "OK";
            }
        }

        public bool CicloAtrasado => AlertaCiclo != "OK";
    }
}
