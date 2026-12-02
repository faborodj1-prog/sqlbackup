using System.Diagnostics;
using System.Text;

namespace SqlBackup
{
    /// <summary>
    /// Verifica e cria/atualiza a Tarefa Agendada no Windows Task Scheduler.
    /// Roda o executável a cada X horas como SYSTEM com privilégio HIGHEST.
    ///
    /// CORREÇÃO v22:
    ///  - Registra CodePagesEncodingProvider para suporte ao encoding 850 no .NET 6+.
    ///  - Quando o intervalo está desatualizado, EXCLUI a tarefa antes de recriar,
    ///    garantindo que o novo trigger seja aplicado corretamente.
    /// </summary>
    public class SchedulerManager
    {
        private readonly BackupConfig _cfg;

        public SchedulerManager(BackupConfig cfg) => _cfg = cfg;

        /// <summary>
        /// Remove TODAS as tarefas agendadas cujo nome contenha "SqlBackup" (case-insensitive).
        /// Garante que não haja tarefas residuais do modo "Agendador" acumulando quando o
        /// sistema opera em modo "Servico". Chamado pelo motor no modo Servico e pelo
        /// Config ao instalar o serviço.
        /// </summary>
        public void LimparTarefasAntigas()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            try
            {
                var result = Executar("schtasks", "/query /fo CSV /nh");
                if (string.IsNullOrWhiteSpace(result.Output)) return;

                var encontradas = new List<string>();
                foreach (var linha in result.Output.Split('\n'))
                {
                    var l = linha.Trim();
                    if (string.IsNullOrEmpty(l)) continue;
                    var partes = l.Split(',');
                    if (partes.Length == 0) continue;

                    // CSV: "Nome da Tarefa","Próx. Execução","Status"
                    // O nome pode vir com prefixo de pasta: "\\Pasta\\Tarefa"
                    var nome = partes[0].Trim('"', ' ');
                    if (nome.IndexOf("SqlBackup", StringComparison.OrdinalIgnoreCase) >= 0)
                        encontradas.Add(nome);
                }

                if (encontradas.Count == 0)
                {
                    Logger.Info("[Task Scheduler] Nenhuma tarefa SqlBackup residual encontrada.");
                    return;
                }

                Logger.Warn($"[Task Scheduler] {encontradas.Count} tarefa(s) residual(is) detectada(s). Removendo...");
                foreach (var nome in encontradas)
                {
                    var r = Executar("schtasks", $"/delete /tn \"{nome}\" /f");
                    if (r.ExitCode == 0)
                        Logger.Ok($"[Task Scheduler] Removida: {nome}");
                    else
                        Logger.Warn($"[Task Scheduler] Falha ao remover '{nome}' (ExitCode={r.ExitCode}).");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Task Scheduler] Erro ao limpar tarefas residuais: {ex.Message}");
            }
        }

        public void GarantirTarefa(string exePath)
        {
            // Necessário no .NET 6+ para usar encoding 850 (OEM/DOS usado pelo schtasks)
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            // Remove quaisquer tarefas SqlBackup com nomes diferentes antes de criar a correta.
            // Evita duplicatas quando TaskName foi renomeado entre versões.
            LimparTarefasAntigas();

            Logger.Sep();
            Logger.Info($"Verificando tarefa agendada: \"{_cfg.TaskName}\"");

            if (TarefaExiste())
            {
                if (IntervalCorreto())
                {
                    Logger.Ok($"Tarefa já existe com intervalo correto ({_cfg.IntervalHoras}h). Nenhuma ação necessária.");
                    return;
                }

                Logger.Warn($"Intervalo desatualizado. Excluindo e recriando com {_cfg.IntervalHoras}h...");
                ExcluirTarefa();
            }
            else
            {
                Logger.Info($"Tarefa não encontrada. Criando (intervalo: {_cfg.IntervalHoras}h)...");
            }

            CriarTarefa(exePath);
        }

        // ----------------------------------------------------------------

        private bool TarefaExiste()
            => Executar("schtasks", $"/query /tn \"{_cfg.TaskName}\"").ExitCode == 0;

        private void ExcluirTarefa()
        {
            var r = Executar("schtasks", $"/delete /tn \"{_cfg.TaskName}\" /f");
            if (r.ExitCode == 0)
                Logger.Ok("Tarefa anterior excluída com sucesso.");
            else
                Logger.Warn($"Não foi possível excluir a tarefa anterior (ExitCode={r.ExitCode}).");
        }

        /// <summary>
        /// Verifica se a tarefa agendada tem o intervalo E a hora de início corretos.
        /// Retorna false se não conseguir confirmar — força recriação por segurança.
        /// </summary>
        private bool IntervalCorreto()
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks",
                    $"/query /tn \"{_cfg.TaskName}\" /fo LIST /v")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                    StandardOutputEncoding = Encoding.GetEncoding(850),
                };

                using var p = Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();

                // schtasks /fo LIST /v exibe linhas como:
                //   "Modificador de Agendamento: 2"   (PT-BR)
                //   "Repetition Interval:"            (EN)
                //   "Hora de Início: 01:00:00"        (PT-BR)
                //   "Start Time: 01:00:00"            (EN)
                bool intervalOk  = false;
                bool horaIniOk   = true; // default true: se linha não encontrada, não bloqueia

                // Hora esperada para alinhamento (HH:mm) — ex: "01:00"
                string? horaEsperada = TimeSpan.TryParse(_cfg.HoraFull, out var hf)
                    ? hf.ToString(@"hh\:mm") : null;

                foreach (var linha in output.Split('\n'))
                {
                    var l   = linha.Trim();
                    var idx = l.IndexOf(':');
                    if (idx < 0) continue;
                    var valor = l[(idx + 1)..].Trim();

                    // ── Verificação do intervalo ──────────────────────────
                    bool ehModificador =
                        l.StartsWith("Modificador",         StringComparison.OrdinalIgnoreCase) ||
                        l.StartsWith("Schedule Type",       StringComparison.OrdinalIgnoreCase) ||
                        l.StartsWith("Repetition Interval", StringComparison.OrdinalIgnoreCase) ||
                        l.IndexOf("Modifier", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (ehModificador)
                    {
                        intervalOk = valor == _cfg.IntervalHoras.ToString()
                                  || valor.Contains(_cfg.IntervalHoras.ToString());
                        if (!intervalOk)
                            Logger.Info($"Intervalo atual: '{valor}' | Esperado: '{_cfg.IntervalHoras}'");
                        continue;
                    }

                    // ── Verificação da hora de início (alinhamento) ───────
                    bool ehHoraInicio =
                        l.StartsWith("Hora de In",  StringComparison.OrdinalIgnoreCase) || // PT-BR "Hora de Início"
                        l.StartsWith("Start Time",  StringComparison.OrdinalIgnoreCase);   // EN

                    if (ehHoraInicio && horaEsperada != null)
                    {
                        // valor ex: "01:00:00" — compara com prefixo "01:00"
                        horaIniOk = valor.StartsWith(horaEsperada);
                        if (!horaIniOk)
                            Logger.Info($"Hora de início atual: '{valor}' | Esperado: '{horaEsperada}'. Recriando para realinhar.");
                    }
                }

                if (!intervalOk)
                {
                    Logger.Warn("Não foi possível confirmar o intervalo da tarefa. Recriando por segurança.");
                    return false;
                }

                return intervalOk && horaIniOk;
            }
            catch (Exception ex)
            {
                Logger.Warn($"Erro ao verificar intervalo da tarefa: {ex.Message}. Recriando por segurança.");
                return false;
            }
        }

        private void CriarTarefa(string exePath)
        {
            // Alinha o trigger ao HoraFull (ex: "01:00") — garante slots fixos
            var horaIni = TimeSpan.TryParse(_cfg.HoraFull, out var hf)
                ? hf.ToString(@"hh\:mm") : "00:00";

            var args = string.Join(" ", new[]
            {
                "/create",
                $"/tn \"{_cfg.TaskName}\"",
                $"/tr \"\\\"{exePath}\\\"\"",
                "/sc hourly",
                $"/mo {_cfg.IntervalHoras}",
                $"/st {horaIni}",   // alinhado ao HoraFull
                "/rl HIGHEST",
                "/ru SYSTEM",
                "/f"
            });

            if (Executar("schtasks", args).ExitCode != 0)
            {
                Logger.Error("Falha ao criar a tarefa. Verifique se o processo tem permissão de Administrador.");
                return;
            }

            Logger.Ok($"Tarefa \"{_cfg.TaskName}\" criada com intervalo de {_cfg.IntervalHoras}h.");

            // Habilita WakeToRun (acorda o servidor para executar)
            var ps = $"$t = Get-ScheduledTask -TaskName '{_cfg.TaskName}' -ErrorAction SilentlyContinue;" +
                     "$t.Settings.WakeToRun = $true; Set-ScheduledTask -InputObject $t 2>$null";
            Executar("powershell", $"-NoLogo -NonInteractive -Command \"{ps}\"");
            Logger.Ok("WakeToRun habilitado.");
        }

        private static (int ExitCode, string Output) Executar(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
                StandardOutputEncoding = Encoding.GetEncoding(850),
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, output);
        }
    }
}