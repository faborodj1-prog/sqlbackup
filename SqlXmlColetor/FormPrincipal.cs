using System.IO.Compression;
using System.Text;
using Microsoft.Win32;

namespace SqlXmlColetor;

public sealed class FormPrincipal : Form
{
    // ── Core ─────────────────────────────────────────────────────────────────
    private readonly ColetorDb      _db      = new();
    private readonly ColetorService _svc;

    // ── Tray ─────────────────────────────────────────────────────────────────
    private readonly NotifyIcon  _tray;
    private readonly ContextMenuStrip _trayMenu = new();

    // ── Painel web local ──────────────────────────────────────────────────────
    private readonly LocalWebServer _webServer;

    // ── Status bar ───────────────────────────────────────────────────────────
    private readonly StatusStrip  _strip     = new();
    private readonly ToolStripStatusLabel _lblStatus    = new();
    private readonly ToolStripStatusLabel _lblUltima    = new();
    private readonly ToolStripStatusLabel _lblTotal     = new();

    // ── Tabs ─────────────────────────────────────────────────────────────────
    private readonly TabControl     _tabs        = new();
    private readonly TabClientes    _tabClientes;
    private readonly TabDocumentos  _tabDocs;
    private readonly TabConfig      _tabConfig;

    public FormPrincipal()
    {
        _svc       = new ColetorService(_db);
        _webServer = new LocalWebServer(_db, _svc);
        _webServer.Start();
        _tabClientes = new TabClientes(_db, _svc);
        _tabDocs     = new TabDocumentos(_db);
        _tabConfig   = new TabConfig(_db, _svc);
        _tabConfig.ClientesSincronizados = () =>
        {
            if (InvokeRequired) Invoke(() => _tabClientes.Recarregar());
            else _tabClientes.Recarregar();
        };

        // ── Tray icon ────────────────────────────────────────────────────────
        _tray = new NotifyIcon
        {
            Icon    = SystemIcons.Information,
            Text    = "XML Coletor",
            Visible = true,
        };
        ConstruirMenuTray();
        _tray.DoubleClick     += (_, _) => MostrarJanela();
        _tray.BalloonTipTitle  = "XML Coletor";

        // ── Form ─────────────────────────────────────────────────────────────
        Text            = "XML Coletor — NF-e / NFC-e";
        Size            = new Size(1100, 680);
        MinimumSize     = new Size(800, 500);
        StartPosition   = FormStartPosition.CenterScreen;
        BackColor       = Color.FromArgb(248, 248, 248);
        Font            = new Font("Segoe UI", 9f);
        Icon            = SystemIcons.Information;

        // ── Status strip ─────────────────────────────────────────────────────
        _lblStatus.Spring      = true;
        _lblStatus.TextAlign   = ContentAlignment.MiddleLeft;
        _lblStatus.Text        = "Aguardando...";
        _lblUltima.Text        = "";
        _lblUltima.AutoSize    = true;
        _lblTotal.Text         = "";
        _lblTotal.AutoSize     = true;
        _strip.Items.AddRange(new ToolStripItem[] { _lblStatus, _lblUltima, new ToolStripSeparator(), _lblTotal });
        _strip.SizingGrip      = false;

        // ── Tabs ─────────────────────────────────────────────────────────────
        _tabs.Dock         = DockStyle.Fill;
        _tabs.Font         = new Font("Segoe UI", 9.5f);
        _tabs.ImageList    = BuildTabIcons();
        _tabs.TabPages.Add(new TabPage { Text = "👥 Clientes",    Name = "pgClientes"   });
        _tabs.TabPages.Add(new TabPage { Text = "📄 Documentos",  Name = "pgDocumentos" });
        _tabs.TabPages.Add(new TabPage { Text = "⚙ Configurações", Name = "pgConfig"    });

        _tabClientes.Dock  = DockStyle.Fill;
        _tabDocs.Dock      = DockStyle.Fill;
        _tabConfig.Dock    = DockStyle.Fill;

        _tabs.TabPages[0].Controls.Add(_tabClientes);
        _tabs.TabPages[1].Controls.Add(_tabDocs);
        _tabs.TabPages[2].Controls.Add(_tabConfig);

        Controls.Add(_tabs);
        Controls.Add(_strip);

        // ── Eventos do serviço ───────────────────────────────────────────────
        _svc.StatusChanged    += OnStatusChanged;
        _svc.ColetaConcluida  += OnColetaConcluida;

        // ── Fecha para bandeja, não encerra ──────────────────────────────────
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                _tray.ShowBalloonTip(2000, "XML Coletor", "Rodando em segundo plano.", ToolTipIcon.Info);
            }
        };

        // ── Inicia serviço ───────────────────────────────────────────────────
        var cfg = _db.LerConfig();
        _svc.Configurar(cfg.IntervalMinutos > 0 ? cfg.IntervalMinutos : 30);
        _svc.Iniciar();

        // Refresca tab clientes ao trocar
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_tabs.SelectedTab?.Name == "pgClientes")  _tabClientes.Recarregar();
            if (_tabs.SelectedTab?.Name == "pgDocumentos") _tabDocs.RecarregarFiltros();
        };
    }

    private void ConstruirMenuTray()
    {
        var itAbrir    = new ToolStripMenuItem("Abrir");
        var itPainel   = new ToolStripMenuItem("🌐 Painel Web (localhost:5100)");
        var itRelat    = new ToolStripMenuItem("📊 Relatórios");
        var itColetar  = new ToolStripMenuItem("Coletar agora");
        var itPausa    = new ToolStripMenuItem("⏸ Pausar coleta (todos os Workers)");
        var itSep      = new ToolStripSeparator();
        var itFechar   = new ToolStripMenuItem("Fechar");

        itAbrir.Click   += (_, _) => MostrarJanela();
        itRelat.Click   += (_, _) => JanelaWeb.AbrirRelatorios();
        itColetar.Click += async (_, _) => await _svc.ColetarAgora();
        itPausa.Click   += async (_, _) => await AlternarPausaAsync();
        _svc.PausaChanged += () => { try { BeginInvoke(() => itPausa.Text = _svc.ColetaPausada == true ? "▶ Liberar coleta (Workers pausados)" : "⏸ Pausar coleta (todos os Workers)"); } catch { } };
        _trayMenu.Opening += async (_, _) => await _svc.ConsultarPausaAsync();
        itPainel.Click  += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            { FileName = $"http://localhost:{LocalWebServer.Port}", UseShellExecute = true });
        itFechar.Click  += (_, _) => { _tray.Visible = false; Application.Exit(); };

        _trayMenu.Items.AddRange(new ToolStripItem[] { itAbrir, itPainel, itRelat, itColetar, itPausa, itSep, itFechar });
        _tray.ContextMenuStrip = _trayMenu;
    }

    /// <summary>Pausa ou libera a coleta de XML nos Workers (comando vai ao monitor; vale no próximo ciclo deles).</summary>
    internal async Task AlternarPausaAsync()
    {
        await _svc.ConsultarPausaAsync();
        var pausar = _svc.ColetaPausada != true;
        var txt = pausar
            ? "Pausar a coleta de XML?\n\nOs Workers de TODOS os clientes param no próximo ciclo (até 15 min) e o monitor não apaga nada enquanto estiver pausado. Os documentos continuam no ERP e são capturados quando você liberar."
            : "Liberar a coleta de XML?\n\nOs Workers retomam no próximo ciclo (até 15 min).";
        if (MessageBox.Show(this, txt, pausar ? "Pausar coleta" : "Liberar coleta", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var erro = await _svc.DefinirPausaAsync(pausar);
        if (erro != null) MessageBox.Show(this, erro, "Pausa da coleta", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private static ImageList BuildTabIcons() => new() { ColorDepth = ColorDepth.Depth32Bit };

    private void MostrarJanela()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OnStatusChanged(string status)
    {
        if (InvokeRequired) { Invoke(() => OnStatusChanged(status)); return; }
        _lblStatus.Text = status;
        _lblTotal.Text  = $"Total local: {_svc.TotalLocal:N0}";
        if (_svc.UltimaColeta > DateTime.MinValue)
            _lblUltima.Text = $"Última: {_svc.UltimaColeta:dd/MM HH:mm}  |  Próxima: {_svc.ProximaColeta:dd/MM HH:mm}";
    }

    private void OnColetaConcluida()
    {
        if (InvokeRequired) { Invoke(OnColetaConcluida); return; }
        if (_tabs.SelectedTab?.Name == "pgClientes")  _tabClientes.Recarregar();
        if (_tabs.SelectedTab?.Name == "pgDocumentos") _tabDocs.RecarregarFiltros();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _webServer.Stop(); _svc.Dispose(); _tray.Dispose(); _trayMenu.Dispose(); }
        base.Dispose(disposing);
    }
}
