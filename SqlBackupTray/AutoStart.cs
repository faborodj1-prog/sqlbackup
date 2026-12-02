using Microsoft.Win32;

namespace SqlBackupTray
{
    /// <summary>
    /// Gerencia o registro de auto-start no Windows.
    /// HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run
    /// </summary>
    public static class AutoStart
    {
        private const string REG_KEY  = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string REG_NAME = "SqlBackupTray";

        /// <summary>
        /// Registra automaticamente no primeiro uso.
        /// Não pergunta — simplesmente adiciona.
        /// O usuário pode remover pelo menu de contexto do ícone.
        /// </summary>
        public static void RegistrarSeNecessario()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REG_KEY, writable: true);
                if (key == null) return;

                if (key.GetValue(REG_NAME) != null) return; // já registrado

                var exePath = Environment.ProcessPath
                              ?? Path.Combine(AppContext.BaseDirectory, "SqlBackupTray.exe");

                key.SetValue(REG_NAME, $"\"{exePath}\"");
            }
            catch { /* sem permissão — ignora */ }
        }

        public static bool EstaRegistrado()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REG_KEY);
                return key?.GetValue(REG_NAME) != null;
            }
            catch { return false; }
        }

        public static void Registrar()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REG_KEY, writable: true);
                if (key == null) return;
                var exePath = Environment.ProcessPath
                              ?? Path.Combine(AppContext.BaseDirectory, "SqlBackupTray.exe");
                key.SetValue(REG_NAME, $"\"{exePath}\"");
            }
            catch { }
        }

        public static void Remover()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(REG_KEY, writable: true);
                key?.DeleteValue(REG_NAME, throwOnMissingValue: false);
            }
            catch { }
        }
    }
}
