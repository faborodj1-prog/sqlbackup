using Microsoft.Win32;
using Newtonsoft.Json;
using SqlBackupTray.Orquestrador;

namespace SqlBackupTray
{
    /// <summary>
    /// Aplicação de bandeja que monitora o ultimo_status.json
    /// gerado pelo SqlBackup.exe (motor / serviço).
    /// Lê o arquivo a cada 30 segundos e atualiza o ícone.
    /// </summary>
    public class TrayApp : ApplicationContext
    {
        // ── Constantes ───────────────────────────────────────────────
        private const string REG_KEY     = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string REG_NAME    = "SqlBackupTray";
        private const int    INTERVALO_MS = 30_000; // 30 segundos

        // ── Componentes UI ───────────────────────────────────────────
        private readonly NotifyIcon      _notify;
        private readonly ContextMenuStrip _menu;
        private readonly System.Windows.Forms.Timer _timer;

        // ── Ícones ───────────────────────────────────────────────────
        private readonly Icon _iconOk;
        private readonly Icon _iconRodando;
        private readonly Icon _iconErro;
        private readonly Icon _iconAlerta;
        private readonly Icon _iconAmarelo;   // ciclo atrasado — amarelo
        private readonly Icon _iconSemInfo;

        // ── Orquestrador ─────────────────────────────────────────────
        private readonly BackupOrquestrador _orquestrador = new();

        // ── Estado ───────────────────────────────────────────────────
        private UltimoStatus _status     = new();
        private string       _statusPath = "";   // caminho do ultimo_status.json
        private string       _ultimoAlertaCiclo = "OK"; // controla log de ciclo pulado

        // ── Itens do menu (atualizado dinamicamente) ─────────────────
        private readonly ToolStripMenuItem _itemStatus;
        private readonly ToolStripMenuItem _itemBanco;
        private readonly ToolStripMenuItem _itemHora;
        private readonly ToolStripMenuItem _itemProximo;  // próxima execução
        private readonly ToolStripMenuItem _itemAgenda;   // resumo da agenda semanal
        private readonly ToolStripMenuItem _itemAutoStart;

        public TrayApp()
        {
            // Detecta o caminho do status: mesmo diretório do próprio exe
            _statusPath = Path.Combine(
                AppContext.BaseDirectory, "ultimo_status.json");

            // Inicializa o orquestrador (substitui o Task Scheduler)
            _orquestrador.Inicializar(AppContext.BaseDirectory);

            // Ícones
            _iconOk      = CriarIcone(Color.FromArgb(16,  124, 16),  "S");
            _iconRodando = CriarIcone(Color.FromArgb(0,   120, 215), "S");
            _iconErro    = CriarIcone(Color.FromArgb(196, 43,  28),  "S");
            _iconAlerta  = CriarIcone(Color.FromArgb(200, 130, 0),   "S");
            _iconAmarelo = CriarIcone(Color.FromArgb(220, 180, 0),   "S");
            _iconSemInfo = CriarIcone(Color.FromArgb(140, 140, 140), "S");

            // ── Menu ─────────────────────────────────────────────────
            _itemStatus = new ToolStripMenuItem("⏳ Aguardando informações...") { Enabled = false };
            _itemStatus.Font = new Font(_itemStatus.Font, FontStyle.Bold);

            _itemBanco   = new ToolStripMenuItem("Banco: —")              { Enabled = false };
            _itemHora    = new ToolStripMenuItem("Última atualização: —") { Enabled = false };
            _itemProximo = new ToolStripMenuItem("Próximo ciclo: —")      { Enabled = false };

            _itemAgenda = new ToolStripMenuItem("Agenda: —") { Enabled = false };
            _itemAgenda.Font = new Font(_itemAgenda.Font.FontFamily, 7.5f);

            _itemAutoStart = new ToolStripMenuItem("▶  Iniciar com o Windows");
            _itemAutoStart.Click += ToggleAutoStart;
            AtualizarMenuAutoStart();

            _menu = new ContextMenuStrip();
            _menu.Items.Add(_itemStatus);
            _menu.Items.Add(_itemBanco);
            _menu.Items.Add(_itemHora);
            _menu.Items.Add(_itemProximo);
            _menu.Items.Add(_itemAgenda);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("▶  Executar Backup Agora",  null, ExecutarAgora);
            _menu.Items.Add("📋  Ver Histórico",          null, AbrirHistorico);
            _menu.Items.Add("📋  Ver Log de Hoje",        null, AbrirLog);
            _menu.Items.Add("📁  Abrir Pasta Backup",     null, AbrirPasta);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_itemAutoStart);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("✕  Fechar Monitor",          null, (_, _) => Sair());

            // ── NotifyIcon ───────────────────────────────────────────
            _notify = new NotifyIcon
            {
                Icon             = _iconSemInfo,
                Text             = "SqlBackup Monitor",
                ContextMenuStrip = _menu,
                Visible          = true,
            };
            _notify.DoubleClick += (_, _) => AbrirLog(null, EventArgs.Empty);

            // ── Timer — lê status a cada 30s ─────────────────────────
            _timer = new System.Windows.Forms.Timer { Interval = INTERVALO_MS };
            _timer.Tick += (_, _) => LerStatus();
            _timer.Start();

            // Lê imediatamente na inicialização
            LerStatus();
        }

        // ================================================================
        // LER STATUS
        // ================================================================
        private void LerStatus()
        {
            // Atualiza o item de agenda com o próximo horário de cada operação
            AtualizarItemAgenda();

            try
            {
                var caminhoStatus = EncontrarArquivoStatus();
                if (caminhoStatus == null)
                {
                    // Sem status file ainda: usa dados do SQLite para exibir próxima execução
                    var (rodandoDb, proximaDb, _, _, _) = _orquestrador.LerEstado();
                    var proximaDbStr = proximaDb.HasValue
                        ? $"{proximaDb.Value:dd/MM HH:mm}"
                        : "aguardando...";
                    var estadoStr = rodandoDb ? "🔵 Motor em execução..." : "⏳ Aguardando primeiro backup...";

                    SetIcone(rodandoDb ? _iconRodando : _iconSemInfo,
                        "SqlBackup Monitor — Aguardando",
                        estadoStr, "", "", proximaDbStr);
                    return;
                }

                var json = File.ReadAllText(caminhoStatus);
                var s    = JsonConvert.DeserializeObject<UltimoStatus>(json);
                if (s == null) return;

                _status     = s;
                _statusPath = caminhoStatus;

                // ── Tempo decorrido desde o último backup ─────────────
                var minutos  = (int)(DateTime.Now - s.Atualizado).TotalMinutes;
                var tempoStr = minutos < 1    ? "agora"
                             : minutos < 60   ? $"{minutos} min atrás"
                             : minutos < 1440 ? $"{minutos / 60}h atrás"
                             : $"{minutos / 1440}d atrás";

                var horaStr = s.Atualizado == DateTime.MinValue
                    ? "—"
                    : $"{s.Atualizado:dd/MM HH:mm} ({tempoStr})";

                // ── Próxima execução ──────────────────────────────────
                var proximoStr = s.ProximaExecucao == DateTime.MinValue
                    ? "—"
                    : s.ProximaExecucao <= DateTime.Now
                        ? $"{s.ProximaExecucao:dd/MM HH:mm} (aguardando...)"
                        : $"{s.ProximaExecucao:dd/MM HH:mm}";

                // ── Avalia atraso do ciclo ────────────────────────────
                // Só avalia atraso quando o último estado foi OK ou Alerta
                // (não avalia se está Rodando — está executando agora)
                var alertaCiclo = s.Estado == "Rodando" ? "OK" : s.AlertaCiclo;

                // Registra no log quando o ciclo passa a ficar atrasado
                // e quando volta ao normal — evita spam de log
                if (alertaCiclo != _ultimoAlertaCiclo)
                {
                    if (alertaCiclo == "Amarelo")
                        RegistrarLogCiclo(s, $"AVISO  — Ciclo atrasado +30min. Próximo era: {s.ProximaExecucao:dd/MM/yyyy HH:mm}");
                    else if (alertaCiclo == "Vermelho")
                        RegistrarLogCiclo(s, $"ALERTA — Ciclo pulado! Sem backup há {minutos}min. Próximo era: {s.ProximaExecucao:dd/MM/yyyy HH:mm}");
                    else if (_ultimoAlertaCiclo != "OK")
                        RegistrarLogCiclo(s, $"OK     — Ciclo retomado após atraso de {minutos}min.");

                    _ultimoAlertaCiclo = alertaCiclo;
                }

                // ── Renderiza estado principal do backup ──────────────
                switch (s.Estado)
                {
                    case "Rodando":
                        SetIcone(_iconRodando,
                            $"SqlBackup — Executando: {s.Banco}",
                            $"🔵 Executando backup — {s.Banco}",
                            s.Banco, horaStr, proximoStr);
                        return; // não avalia atraso enquanto está rodando

                    case "OK":
                        SetIcone(_iconOk,
                            $"SqlBackup — OK: {s.Mensagem}",
                            $"✔ {s.Mensagem}",
                            s.Banco, horaStr, proximoStr);
                        break;

                    case "Erro":
                        SetIcone(_iconErro,
                            $"SqlBackup — ERRO: {s.Mensagem}",
                            $"✘ ERRO: {s.Mensagem}",
                            s.Banco, horaStr, proximoStr);
                        MostrarBalaoSeNovo("✘ Falha no backup", s.Mensagem, ToolTipIcon.Error, s.Atualizado);
                        break;

                    case "Alerta":
                        SetIcone(_iconAlerta,
                            $"SqlBackup — Alerta: {s.Mensagem}",
                            $"⚠ {s.Mensagem}",
                            s.Banco, horaStr, proximoStr);
                        MostrarBalaoSeNovo("⚠ Alerta de backup", s.Mensagem, ToolTipIcon.Warning, s.Atualizado);
                        break;

                    default:
                        SetIcone(_iconSemInfo,
                            "SqlBackup Monitor",
                            $"⏳ {s.Estado}",
                            s.Banco, horaStr, proximoStr);
                        break;
                }

                // ── Sobrepõe ícone e balão se ciclo estiver atrasado ──
                // (tem prioridade sobre o estado OK, mas não sobre Erro)
                if (alertaCiclo == "Vermelho" && s.Estado != "Erro")
                {
                    var atrasoMin = (int)(DateTime.Now - s.ProximaExecucao).TotalMinutes;
                    SetIcone(_iconErro,
                        $"SqlBackup — Ciclo pulado! {s.Banco}",
                        $"🔴 Ciclo pulado — sem backup há {atrasoMin}min além do previsto",
                        s.Banco, horaStr, proximoStr);
                    MostrarBalaoSeNovo(
                        "🔴 Ciclo de backup pulado!",
                        $"Banco: {s.Banco}\nSem backup há {atrasoMin}min além do previsto.\nVerifique o serviço ou o agendador.",
                        ToolTipIcon.Error,
                        s.ProximaExecucao.AddMinutes(60));
                }
                else if (alertaCiclo == "Amarelo" && s.Estado == "OK")
                {
                    var atrasoMin = (int)(DateTime.Now - s.ProximaExecucao).TotalMinutes;
                    SetIcone(_iconAmarelo,
                        $"SqlBackup — Ciclo atrasado: {s.Banco}",
                        $"🟡 Ciclo atrasado {atrasoMin}min — aguardando próxima execução",
                        s.Banco, horaStr, proximoStr);
                    MostrarBalaoSeNovo(
                        "🟡 Ciclo de backup atrasado",
                        $"Banco: {s.Banco}\nO ciclo está {atrasoMin}min além do previsto.",
                        ToolTipIcon.Warning,
                        s.ProximaExecucao.AddMinutes(30));
                }
            }
            catch { /* arquivo em uso ou inexistente — tenta na próxima */ }
        }

        // ================================================================
        // REGISTRAR LOG DE CICLO PULADO
        // Grava no mesmo arquivo de log do motor para rastreabilidade.
        // ================================================================
        private void RegistrarLogCiclo(UltimoStatus s, string mensagem)
        {
            try
            {
                var logDir = string.IsNullOrEmpty(s.LogPath)
                    ? AppContext.BaseDirectory
                    : s.LogPath;

                Directory.CreateDirectory(logDir);
                var logFile = Path.Combine(logDir, $"backup_{DateTime.Now:yyyyMMdd}.log");
                var linha   = $"{DateTime.Now:dd/MM/yyyy HH:mm:ss} [CICLO]   {mensagem}";
                File.AppendAllText(logFile, linha + Environment.NewLine);
            }
            catch { /* não trava o tray por falha de log */ }
        }

        private DateTime _ultimoBalao = DateTime.MinValue;

        private void MostrarBalaoSeNovo(string titulo, string texto, ToolTipIcon tipo, DateTime dataEvento)
        {
            // Só mostra balão se o evento é novo (diferente do último mostrado)
            if (dataEvento <= _ultimoBalao) return;
            _ultimoBalao = dataEvento;

            _notify.BalloonTipTitle = titulo;
            _notify.BalloonTipText  = texto.Length > 200 ? texto[..200] : texto;
            _notify.BalloonTipIcon  = tipo;
            _notify.ShowBalloonTip(6000);
        }

        // ================================================================
        // LOCALIZAR ultimo_status.json
        // Procura no mesmo diretório do Tray, depois tenta ler o
        // appsettings.json para saber a PastaBase configurada.
        // ================================================================
        private string? EncontrarArquivoStatus()
        {
            // 1. Mesmo diretório do Tray
            var local = Path.Combine(AppContext.BaseDirectory, "ultimo_status.json");
            if (File.Exists(local)) return local;

            // 2. Lê appsettings.json para pegar PastaBase
            var settings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (!File.Exists(settings)) return null;

            try
            {
                var json = File.ReadAllText(settings);
                dynamic? cfg = JsonConvert.DeserializeObject(json);
                string? pastaBase = cfg?.Backup?.PastaBase;
                if (pastaBase == null) return null;

                var remoto = Path.Combine(pastaBase, "ultimo_status.json");
                return File.Exists(remoto) ? remoto : null;
            }
            catch { return null; }
        }

        // ================================================================
        // HELPERS UI
        // ================================================================
        private void SetIcone(Icon icone, string tooltip, string statusLine, string banco, string hora, string proximo)
        {
            _notify.Icon = icone;
            _notify.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
            _itemStatus.Text  = statusLine;
            _itemBanco.Text   = string.IsNullOrEmpty(banco)   ? "Banco: —"               : $"Banco: {banco}";
            _itemHora.Text    = string.IsNullOrEmpty(hora)    ? "Última atualização: —"  : $"Atualizado: {hora}";
            _itemProximo.Text = string.IsNullOrEmpty(proximo) ? "Próximo ciclo: —"       : $"Próximo ciclo: {proximo}";
        }

        // ================================================================
        // AGENDA — atualiza o item de resumo no menu
        // ================================================================
        private void AtualizarItemAgenda()
        {
            try
            {
                var agenda = _orquestrador.LerAgenda();
                if (agenda == null) { _itemAgenda.Text = "Agenda: —"; return; }

                var partes = new List<string>();
                if (agenda.ProximoFull.HasValue)
                    partes.Add($"Full: {agenda.ProximoFull.Value:ddd HH:mm}");
                if (agenda.ProximoDbcc.HasValue)
                    partes.Add($"DBCC: {agenda.ProximoDbcc.Value:ddd HH:mm}");
                if (agenda.ProximoIndices.HasValue)
                    partes.Add($"Idx: {agenda.ProximoIndices.Value:ddd HH:mm}");

                _itemAgenda.Text = partes.Count > 0
                    ? string.Join(" | ", partes)
                    : "Agenda: calculando...";
            }
            catch { _itemAgenda.Text = "Agenda: —"; }
        }

        // ================================================================
        // EXECUTAR AGORA (menu manual)
        // ================================================================
        private void ExecutarAgora(object? s, EventArgs e)
        {
            var ok = _orquestrador.ExecutarAgora();
            if (!ok)
                MessageBox.Show("Motor já está em execução ou SqlBackup.exe não encontrado.",
                    "SqlBackup Monitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ================================================================
        // HISTÓRICO — mostra as últimas execuções do SQLite
        // ================================================================
        private void AbrirHistorico(object? s, EventArgs e)
        {
            var registros = _orquestrador.UltimasExecucoes(15);
            if (registros.Count == 0)
            {
                MessageBox.Show("Nenhuma execução registrada ainda.", "Histórico de Backups");
                return;
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"{"Data/Hora",-18} {"Status",-8} {"Tipo",-14} {"Duração",-9} Mensagem");
            sb.AppendLine(new string('─', 80));
            foreach (var r in registros)
            {
                var dur = r.DuracaoSeg > 0 ? $"{r.DuracaoSeg}s" : "—";
                var msg = r.Mensagem.Length > 35 ? r.Mensagem[..35] + "…" : r.Mensagem;
                sb.AppendLine($"{r.DataHora:dd/MM/yyyy HH:mm}  {r.Status,-8} {r.TipoOp,-14} {dur,-9} {msg}");
            }

            MessageBox.Show(sb.ToString(), "Histórico — últimas 15 execuções",
                MessageBoxButtons.OK, MessageBoxIcon.None);
        }

        private void AbrirLog(object? s, EventArgs e)
        {
            try
            {
                var logDir = string.IsNullOrEmpty(_status.LogPath)
                    ? AppContext.BaseDirectory
                    : _status.LogPath;

                var logHoje = Path.Combine(logDir, $"backup_{DateTime.Now:yyyyMMdd}.log");
                if (!File.Exists(logHoje))
                {
                    var logs = Directory.Exists(logDir)
                        ? Directory.GetFiles(logDir, "backup_*.log").OrderByDescending(f => f).ToArray()
                        : Array.Empty<string>();
                    if (logs.Length == 0) { MessageBox.Show("Nenhum log encontrado.", "SqlBackup Monitor"); return; }
                    logHoje = logs[0];
                }
                System.Diagnostics.Process.Start("notepad.exe", logHoje);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Não foi possível abrir o log:\n{ex.Message}", "SqlBackup Monitor");
            }
        }

        private void AbrirPasta(object? s, EventArgs e)
        {
            try
            {
                var pasta = string.IsNullOrEmpty(_status.PastaBase)
                    ? AppContext.BaseDirectory
                    : _status.PastaBase;
                if (Directory.Exists(pasta))
                    System.Diagnostics.Process.Start("explorer.exe", pasta);
                else
                    MessageBox.Show($"Pasta não encontrada:\n{pasta}", "SqlBackup Monitor");
            }
            catch { }
        }

        // ================================================================
        // AUTO START (registro do Windows)
        // ================================================================
        private void ToggleAutoStart(object? s, EventArgs e)
        {
            using var key = Registry.CurrentUser.OpenSubKey(REG_KEY, writable: true);
            if (key == null) return;

            if (key.GetValue(REG_NAME) != null)
            {
                key.DeleteValue(REG_NAME, throwOnMissingValue: false);
                MessageBox.Show("SqlBackupTray removido do inicialização automática.",
                    "SqlBackup Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                var exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
                key.SetValue(REG_NAME, $"\"{exePath}\"");
                MessageBox.Show("SqlBackupTray adicionado à inicialização automática.\nVai iniciar automaticamente no próximo login.",
                    "SqlBackup Monitor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            AtualizarMenuAutoStart();
        }

        private void AtualizarMenuAutoStart()
        {
            using var key = Registry.CurrentUser.OpenSubKey(REG_KEY);
            bool ativo = key?.GetValue(REG_NAME) != null;
            _itemAutoStart.Text    = ativo ? "✔  Iniciar com o Windows (ativo)" : "▶  Iniciar com o Windows";
            _itemAutoStart.Checked = ativo;
        }

        private void Sair()
        {
            _timer.Stop();
            _notify.Visible = false;
            _notify.Dispose();
            Application.Exit();
        }

        // ================================================================
        // GERAR ÍCONE 16x16 VIA GDI
        // ================================================================
        private static Icon CriarIcone(Color cor, string letra)
        {
            using var bmp = new Bitmap(16, 16);
            using var g   = Graphics.FromImage(bmp);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(cor);
            g.FillEllipse(brush, 1, 1, 13, 13);
            using var pen = new Pen(Color.FromArgb(80,
                Math.Max(0, cor.R - 60),
                Math.Max(0, cor.G - 60),
                Math.Max(0, cor.B - 60)), 1f);
            g.DrawEllipse(pen, 1, 1, 13, 13);
            using var font   = new Font("Arial", 7f, FontStyle.Bold);
            using var brush2 = new SolidBrush(Color.White);
            g.DrawString(letra, font, brush2, 3f, 2f);
            return Icon.FromHandle(bmp.GetHicon());
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _orquestrador.Dispose();
                _timer.Dispose();
                _menu.Dispose();
                _iconOk.Dispose();
                _iconRodando.Dispose();
                _iconErro.Dispose();
                _iconAlerta.Dispose();
                _iconAmarelo.Dispose();
                _iconSemInfo.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
