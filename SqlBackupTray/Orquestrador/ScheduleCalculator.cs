using Newtonsoft.Json;

namespace SqlBackupTray.Orquestrador
{
    internal record ProximosHorarios(
        DateTime? ProximoFull,
        DateTime? ProximoDbcc,
        DateTime? ProximoIndices,
        DateTime  ProximoIncremental,
        bool      DentroJanelaFull,
        string    ResumoSemana
    );

    /// <summary>
    /// Calcula os próximos horários de cada operação a partir da configuração.
    /// Não persiste nada — apenas computa para exibição no menu do Tray.
    /// </summary>
    internal static class ScheduleCalculator
    {
        /// <param name="ultimaExecucaoFull">
        /// Instante real em que o último FULL concluiu (lido do SQLite).
        /// Se informado, o TimeOfDay é usado como âncora dos slots incrementais
        /// em vez do HoraFull configurado — garante alinhamento ao FULL real.
        /// </param>
        public static ProximosHorarios? Calcular(string appsettingsPath, DateTime? ultimaExecucao,
            int intervalHoras, DateTime? ultimaExecucaoFull = null)
        {
            try
            {
                if (!File.Exists(appsettingsPath)) return null;

                dynamic? cfg = JsonConvert.DeserializeObject(File.ReadAllText(appsettingsPath));
                if (cfg?.Backup == null) return null;

                var agora = DateTime.Now;

                // ── Lê configurações ──────────────────────────────────────
                var diasFull    = (cfg.Backup.DiasFull as Newtonsoft.Json.Linq.JArray)
                                  ?.ToObject<List<string>>()
                                  ?? new List<string> { "Segunda" };

                string horaFullStr   = (string?)cfg.Backup.HoraFull          ?? "01:00";
                string diaSemDbcc    = (string?)cfg.Backup.DiaSemanaDbcc      ?? "Sábado";
                string horaDbccStr   = (string?)cfg.Backup.HoraDbcc           ?? "23:00";
                string diaSemIndices = (string?)cfg.Backup.DiaSemanaIndices   ?? "Domingo";
                string horaIndStr    = (string?)cfg.Backup.HoraIndices        ?? "02:00";
                string? janelaIniStr = (string?)cfg.Backup.JanelaFullInicio;
                string? janelaFimStr = (string?)cfg.Backup.JanelaFullFim;

                TimeSpan.TryParse(horaFullStr, out var horaFull);
                TimeSpan.TryParse(horaDbccStr, out var horaDbcc);
                TimeSpan.TryParse(horaIndStr,  out var horaInd);

                // ── Janela de FULL (bloqueia outros processos) ────────────
                bool dentroJanela = false;
                if (TimeSpan.TryParse(janelaIniStr, out var jIni) &&
                    TimeSpan.TryParse(janelaFimStr, out var jFim))
                {
                    var hora = agora.TimeOfDay;
                    dentroJanela = jFim > jIni
                        ? hora >= jIni && hora <= jFim
                        : hora >= jIni || hora <= jFim; // cruza meia-noite
                }
                else
                {
                    var hora = agora.TimeOfDay;
                    dentroJanela = hora >= horaFull.Subtract(TimeSpan.FromHours(1)) &&
                                   hora <= horaFull.Add(TimeSpan.FromHours(intervalHoras + 1));
                }

                // ── Próximo Full ──────────────────────────────────────────
                DateTime? proximoFull = ProximoOcorrencia(agora, diasFull, horaFull);

                // ── Próximo DBCC ──────────────────────────────────────────
                DateTime? proximoDbcc = ProximoOcorrencia(agora, new[] { diaSemDbcc }, horaDbcc);

                // ── Próximos Índices ──────────────────────────────────────
                DateTime? proximoInd = ProximoOcorrencia(agora, new[] { diaSemIndices }, horaInd);

                // ── Próximo Incremental (alinhado ao FULL real) ─────────────
                // Âncora preferida = horário real em que o último FULL rodou.
                // Fallback = HoraFull do config (quando nunca houve FULL ainda).
                // Exemplo: FULL rodou às 14:03 → slots: 16:03, 18:03, 20:03…
                var ancora = ultimaExecucaoFull?.TimeOfDay ?? horaFull;
                var proximoInc = ProximoSlotAlinhado(agora, ancora, intervalHoras);

                // ── Resumo da semana para exibição ────────────────────────
                var resumo = MontarResumo(diasFull, horaFullStr, diaSemDbcc, horaDbccStr,
                                          diaSemIndices, horaIndStr, intervalHoras);

                return new ProximosHorarios(proximoFull, proximoDbcc, proximoInd,
                                            proximoInc, dentroJanela, resumo);
            }
            catch { return null; }
        }

        // ── Slot incremental alinhado ao HoraFull ────────────────────────
        // Garante que os disparos incrementais caem sempre em slots fixos:
        //   HoraFull + 0×h, HoraFull + 1×h, HoraFull + 2×h, …
        // Exemplo: HoraFull=02:00, interval=2h → slots: 02:00, 04:00, 06:00, …, 00:00
        // Se agora=09:48 → retorna 10:00; se agora=10:01 → retorna 12:00.
        internal static DateTime ProximoSlotAlinhado(DateTime agora, TimeSpan horaFull, int intervalHoras)
        {
            if (intervalHoras <= 0) intervalHoras = 2;
            // Âncora = último disparo esperado do FULL (horaFull no passado mais recente)
            var ancora = agora.Date.Add(horaFull);
            if (ancora > agora) ancora = ancora.AddDays(-1);
            // Quantos intervalos completos já passaram desde a âncora?
            int n = (int)Math.Floor((agora - ancora).TotalHours / intervalHoras);
            // Próximo slot
            var proximo = ancora.AddHours((n + 1) * intervalHoras);
            // Segurança: nunca retornar um instante no passado (edge case floating-point)
            if (proximo <= agora) proximo = agora.AddMinutes(1);
            return proximo;
        }

        // ── Acha a próxima ocorrência de um dia/hora nos próximos 7 dias ─
        private static DateTime? ProximoOcorrencia(DateTime agora,
            IEnumerable<string> diasSemana, TimeSpan hora)
        {
            for (int d = 0; d <= 7; d++)
            {
                var data = agora.Date.AddDays(d);
                if (!diasSemana.Contains(NomeDia(data.DayOfWeek))) continue;

                var candidato = data.Add(hora);
                if (candidato > agora) return candidato;
            }
            return null;
        }

        private static string MontarResumo(List<string> diasFull, string horaFull,
            string diaSemDbcc, string horaDbcc, string diaSemInd, string horaInd, int interval)
        {
            var dias = string.Join("/", diasFull);
            return $"Full: {dias} {horaFull} | Inc: a cada {interval}h | " +
                   $"DBCC: {diaSemDbcc} {horaDbcc} | Índices: {diaSemInd} {horaInd}";
        }

        internal static string NomeDia(DayOfWeek d) => d switch
        {
            DayOfWeek.Sunday    => "Domingo",
            DayOfWeek.Monday    => "Segunda",
            DayOfWeek.Tuesday   => "Terça",
            DayOfWeek.Wednesday => "Quarta",
            DayOfWeek.Thursday  => "Quinta",
            DayOfWeek.Friday    => "Sexta",
            DayOfWeek.Saturday  => "Sábado",
            _                   => ""
        };
    }
}
