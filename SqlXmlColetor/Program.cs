using SqlXmlColetor;

Application.EnableVisualStyles();
Application.SetCompatibleTextRenderingDefault(false);
Application.SetHighDpiMode(HighDpiMode.SystemAware);

// Mutex para evitar múltiplas instâncias
using var mutex = new Mutex(true, "SqlXmlColetor_Singleton", out var novo);
if (!novo)
{
    MessageBox.Show("SqlXml Coletor já está em execução.", "Aviso",
        MessageBoxButtons.OK, MessageBoxIcon.Information);
    return;
}

var minimizado = args.Contains("--minimized");
var form = new FormPrincipal();

if (!minimizado)
    form.Show();

Application.Run();
