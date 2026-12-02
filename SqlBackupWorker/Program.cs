using SqlBackupWorker;

// ============================================================
//  SqlBackupWorker.exe — Serviço Windows de Backup
//  Modo headless: roda sem sessão de usuário ativa.
//  Instalar: sc create SqlBackupService binPath= "<caminho>" start= auto
//  Alternativa interativa: SqlBackupTray.exe (servidor com login)
// ============================================================

IHost host = Host.CreateDefaultBuilder(args)
    .UseWindowsService(options =>
        options.ServiceName = "SqlBackupService")
    .ConfigureAppConfiguration((_, config) =>
        config
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false))
    .ConfigureServices(services =>
        services.AddHostedService<BackupWorker>())
    .ConfigureLogging(logging =>
    {
        logging.ClearProviders();
        // EventLog: visível no Visualizador de Eventos do Windows
        if (OperatingSystem.IsWindows())
            logging.AddEventLog(s =>
            {
                s.SourceName = "SqlBackup Worker";
                s.LogName    = "Application";
            });
    })
    .Build();

host.Run();
