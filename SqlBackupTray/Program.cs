using SqlBackupTray;
using System.Windows.Forms;

Application.EnableVisualStyles();
Application.SetCompatibleTextRenderingDefault(false);

// Garante instância única — não abre dois ícones na bandeja
using var mutex = new Mutex(true, "SqlBackupTray_SingleInstance", out bool novo);
if (!novo)
{
    MessageBox.Show("SqlBackup Monitor já está em execução na bandeja do sistema.",
        "SqlBackup Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
    return;
}

// Registra no auto-start na primeira execução
AutoStart.RegistrarSeNecessario();

// Inicia o contexto de aplicação com o ícone na bandeja
Application.Run(new TrayApp());
