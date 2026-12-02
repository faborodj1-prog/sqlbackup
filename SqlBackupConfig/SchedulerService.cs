using System.Diagnostics;

namespace SqlBackupConfig
{
    /// <summary>
    /// Gerencia a Tarefa Agendada no Windows Task Scheduler via schtasks.exe
    /// </summary>
    public static class SchedulerService
    {
        public record TaskStatus(
            bool   Existe,
            string Estado,        // "Pronto", "Em execução", "Desativado", etc.
            string UltimaExec,
            string ProximaExec
        );

        // ----------------------------------------------------------------
        // Consulta o status atual da tarefa
        // ----------------------------------------------------------------
        public static TaskStatus ConsultarStatus(string taskName)
        {
            var resultado = Executar("schtasks",
                $"/query /tn \"{taskName}\" /fo LIST /v");

            if (resultado.ExitCode != 0)
                return new TaskStatus(false, "Não existe", "-", "-");

            string estado     = ExtrairCampo(resultado.Output, "Status:");
            string ultimaExec = ExtrairCampo(resultado.Output, "Última Hora de Execução:");
            string proxExec   = ExtrairCampo(resultado.Output, "Próxima Hora de Execução:");

            // Fallback para inglês (Windows em EN)
            if (string.IsNullOrEmpty(estado))
                estado = ExtrairCampo(resultado.Output, "Status:");
            if (string.IsNullOrEmpty(ultimaExec))
                ultimaExec = ExtrairCampo(resultado.Output, "Last Run Time:");
            if (string.IsNullOrEmpty(proxExec))
                proxExec = ExtrairCampo(resultado.Output, "Next Run Time:");

            return new TaskStatus(
                true,
                string.IsNullOrEmpty(estado)     ? "Desconhecido" : estado,
                string.IsNullOrEmpty(ultimaExec) ? "-" : ultimaExec,
                string.IsNullOrEmpty(proxExec)   ? "-" : proxExec
            );
        }

        // ----------------------------------------------------------------
        // Cria ou atualiza a tarefa (usa /f para forçar sobrescrita)
        // ----------------------------------------------------------------
        public static (bool Ok, string Mensagem) CriarOuAtualizar(
            string taskName,
            string exePath,
            int    intervalHoras)
        {
            // Monta o argumento de agendamento
            var args = string.Join(" ", new[]
            {
                "/create",
                $"/tn \"{taskName}\"",
                $"/tr \"\\\"{exePath}\\\"\"",
                "/sc HOURLY",
                $"/mo {intervalHoras}",
                "/rl HIGHEST",
                "/ru SYSTEM",
                "/f"   // sobrescreve se já existir
            });

            var resultado = Executar("schtasks", args);

            if (resultado.ExitCode != 0)
                return (false, $"Erro ao criar tarefa:\n{resultado.Output}");

            // Habilita WakeToRun via PowerShell
            var ps = $"$t = Get-ScheduledTask -TaskName '{taskName}' -ErrorAction SilentlyContinue;" +
                     "$t.Settings.WakeToRun = $true; Set-ScheduledTask -InputObject $t 2>$null";
            Executar("powershell", $"-NoLogo -NonInteractive -Command \"{ps}\"");

            return (true, $"Tarefa \"{taskName}\" criada/atualizada com sucesso!\n" +
                          $"Intervalo: a cada {intervalHoras} hora(s).");
        }

        // ----------------------------------------------------------------
        // Executa o backup imediatamente (roda a tarefa agendada agora)
        // ----------------------------------------------------------------
        public static (bool Ok, string Mensagem) ExecutarAgora(string taskName)
        {
            var resultado = Executar("schtasks", $"/run /tn \"{taskName}\"");

            return resultado.ExitCode == 0
                ? (true,  "Backup iniciado! Verifique os logs para acompanhar.")
                : (false, $"Erro ao iniciar:\n{resultado.Output}");
        }

        // ----------------------------------------------------------------
        // Helpers internos
        // ----------------------------------------------------------------
        private static (int ExitCode, string Output) Executar(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
                StandardOutputEncoding = System.Text.Encoding.GetEncoding(850), // CP850 do schtasks
            };

            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, output);
        }

        private static string ExtrairCampo(string output, string campo)
        {
            foreach (var linha in output.Split('\n'))
            {
                var idx = linha.IndexOf(campo, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    var valor = linha[(idx + campo.Length)..].Trim();
                    return string.IsNullOrEmpty(valor) ? "-" : valor;
                }
            }
            return "";
        }
    }
}
