using Microsoft.Win32;
using System.Diagnostics;

namespace SqlBackupConfig
{
    /// <summary>
    /// Gerencia o SqlBackupTray.exe a partir do painel de configuração:
    ///   - Registra no HKCU\Run (auto-start)
    ///   - Inicia o processo se ainda não estiver rodando
    /// Espera que o SqlBackupTray.exe esteja na mesma pasta do Config.
    /// </summary>
    public static class TrayManager
    {
        private const string REG_KEY  = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string REG_NAME = "SqlBackupTray";
        private const string EXE_NAME = "SqlBackupTray.exe";

        /// <summary>
        /// Chamado após salvar configurações.
        /// 1. Registra no auto-start (se ainda não estiver)
        /// 2. Inicia o Tray imediatamente (se não estiver rodando)
        /// </summary>
        public static void AtivarTray()
        {
            var exePath = EncontrarTrayExe();
            if (exePath == null) return; // exe não encontrado — silencioso

            RegistrarAutoStart(exePath);
            IniciarSeNecessario(exePath);
        }

        /// <summary>
        /// Retorna true se o SqlBackupTray.exe já está rodando.
        /// </summary>
        public static bool EstaRodando()
        {
            return Process.GetProcessesByName("SqlBackupTray").Length > 0;
        }

        /// <summary>
        /// Retorna true se está registrado no auto-start do Windows.
        /// </summary>
        public static bool EstaNoAutoStart()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REG_KEY);
                return key?.GetValue(REG_NAME) != null;
            }
            catch { return false; }
        }

        // ── Helpers privados ─────────────────────────────────────────

        private static void RegistrarAutoStart(string exePath)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REG_KEY, writable: true);
                if (key == null) return;

                // Só registra se ainda não estiver (ou se o caminho mudou)
                var atual = key.GetValue(REG_NAME) as string;
                var novo  = $"\"{exePath}\"";
                if (atual == novo) return;

                key.SetValue(REG_NAME, novo);
            }
            catch { /* sem permissão — ignora */ }
        }

        private static void IniciarSeNecessario(string exePath)
        {
            try
            {
                if (EstaRodando()) return;

                Process.Start(new ProcessStartInfo
                {
                    FileName        = exePath,
                    UseShellExecute = true,
                });
            }
            catch { /* falha silenciosa — não impede o save */ }
        }

        private static string? EncontrarTrayExe()
        {
            // 1. Mesma pasta do SqlBackupConfig.exe
            var local = Path.Combine(AppContext.BaseDirectory, EXE_NAME);
            if (File.Exists(local)) return local;

            // 2. Pasta pai (estrutura de dev: bin\Debug\...)
            var pai = Path.Combine(
                AppContext.BaseDirectory, "..", EXE_NAME);
            var paiNorm = Path.GetFullPath(pai);
            if (File.Exists(paiNorm)) return paiNorm;

            return null; // não encontrado
        }
    }
}
