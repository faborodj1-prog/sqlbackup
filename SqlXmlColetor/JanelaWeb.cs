using System.Diagnostics;

namespace SqlXmlColetor;

/// <summary>
/// Abre uma página do painel local numa janela própria (sem abas/barra de endereço), maximizada.
/// Usa Edge ou Chrome em "modo app" com perfil separado (assim --start-maximized é sempre respeitado,
/// mesmo com o navegador do usuário já aberto). Sem nenhum dos dois, cai no navegador padrão.
/// </summary>
internal static class JanelaWeb
{
    private static readonly string[] Candidatos =
    {
        @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe",
        @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe",
        @"%ProgramFiles%\Google\Chrome\Application\chrome.exe",
        @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe",
        @"%LocalAppData%\Google\Chrome\Application\chrome.exe",
    };

    public static void Abrir(string url)
    {
        try
        {
            var exe = Candidatos.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists);
            if (exe != null)
            {
                var perfil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SqlXmlColetor", "janela");
                Directory.CreateDirectory(perfil);
                Process.Start(new ProcessStartInfo
                {
                    FileName        = exe,
                    Arguments       = $"--app=\"{url}\" --start-maximized --user-data-dir=\"{perfil}\" --no-first-run --no-default-browser-check",
                    UseShellExecute = false,
                });
                return;
            }
        }
        catch { /* cai no navegador padrão */ }

        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("Não foi possível abrir a janela: " + ex.Message, "XML Coletor"); }
    }

    public static void AbrirRelatorios() => Abrir($"http://localhost:{LocalWebServer.Port}/relatorios");
}
