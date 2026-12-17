using Microsoft.Win32;

namespace SqlXmlColetor;

internal sealed class TabConfig : UserControl
{
    private readonly ColetorDb      _db;
    private readonly ColetorService _svc;

    // Conexão
    private readonly TextBox _txtUrl          = new();
    private readonly TextBox _txtLogin        = new();
    private readonly TextBox _txtSenha        = new();
    private readonly TextBox _txtAdminPw      = new();
    private readonly TextBox _txtBackupMonitorUrl = new();
    private readonly Button  _btnTestar       = new();
    private readonly Label   _lblTesteResult  = new();

    // Coleta
    private readonly NumericUpDown _numInterval    = new();
    private readonly TextBox       _txtDataInicio  = new();
    private readonly NumericUpDown _numRetencao    = new();

    // Sistema
    private readonly CheckBox _chkStartup = new();
    private readonly Button   _btnSalvar  = new();
    private readonly Button   _btnColetar = new();
    private readonly Label    _lblDbPath  = new();

    public TabConfig(ColetorDb db, ColetorService svc)
    {
        _db  = db;
        _svc = svc;
        ConstruirLayout();
        Carregar();
    }

    private void ConstruirLayout()
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var pnl    = new FlowLayoutPanel
        {
            FlowDirection    = FlowDirection.TopDown,
            WrapContents     = false,
            AutoSize         = true,
            AutoSizeMode     = AutoSizeMode.GrowAndShrink,
            Padding          = new Padding(24, 16, 24, 24),
        };

        // Largura dos campos
        const int LBL = 230;
        const int FLD = 320;

        // ── Monitor Remoto ──────────────────────────────────────────────────
        pnl.Controls.Add(CriarSecao("Monitor Remoto (SqlXmlMonitor)"));

        pnl.Controls.Add(CriarLinha("URL do monitor:",           LBL, CriarTxt(_txtUrl,    FLD, "https://sqlxmlmonitor.onrender.com")));
        pnl.Controls.Add(CriarLinha("Login (contador):",         LBL, CriarTxt(_txtLogin,  FLD)));
        pnl.Controls.Add(CriarLinha("Senha:",                    LBL, CriarPw(_txtSenha,   FLD)));
        pnl.Controls.Add(CriarLinha("Admin Password (opcional):",LBL, CriarPw(_txtAdminPw, FLD, "Para ajustar retenção no servidor Render")));
        pnl.Controls.Add(CriarLinha("SqlBackup Monitor (auto-update):", LBL, CriarTxt(_txtBackupMonitorUrl, FLD, "https://sqlbackup-monitor.onrender.com")));

        // Botão testar
        _btnTestar.Text      = "Testar Conexão";
        _btnTestar.AutoSize  = true;
        _btnTestar.Height    = 30;
        _btnTestar.FlatStyle = FlatStyle.Flat;
        _btnTestar.BackColor = Color.FromArgb(100, 116, 139);
        _btnTestar.ForeColor = Color.White;
        _btnTestar.Font      = new Font("Segoe UI", 9f);
        _btnTestar.Click    += async (_, _) => await TestarConexao();
        _lblTesteResult.AutoSize  = true;
        _lblTesteResult.ForeColor = Color.Gray;
        _lblTesteResult.Font      = new Font("Segoe UI", 9f);
        var testeRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(LBL, 0, 0, 8) };
        testeRow.Controls.Add(_btnTestar);
        testeRow.Controls.Add(new Panel { Width = 10, Height = 1 });
        testeRow.Controls.Add(_lblTesteResult);
        pnl.Controls.Add(testeRow);

        // ── Configurações de Coleta ─────────────────────────────────────────
        pnl.Controls.Add(CriarSecao("Configurações de Coleta", marginTop: 20));

        _numInterval.Minimum = 5; _numInterval.Maximum = 1440; _numInterval.Value = 30; _numInterval.Width = 80;
        pnl.Controls.Add(CriarLinha("Intervalo de coleta (min):", LBL, _numInterval));

        pnl.Controls.Add(CriarLinha("Período a importar desde:",  LBL, CriarTxt(_txtDataInicio, 120, "yyyy-MM-dd (vazio = 3 meses)")));

        _numRetencao.Minimum = 1; _numRetencao.Maximum = 3650; _numRetencao.Value = 90; _numRetencao.Width = 80;
        pnl.Controls.Add(CriarLinha("Retenção local (dias):", LBL, _numRetencao));

        pnl.Controls.Add(new Label
        {
            Text      = "Retenção local: XMLs com data de emissão mais antiga que N dias são\nremovidos do banco local. Se tiver Admin Password, também ajusta no Render.",
            AutoSize  = true,
            ForeColor = Color.FromArgb(100, 116, 139),
            Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
            Margin    = new Padding(LBL, 0, 0, 8),
        });

        // ── Sistema ─────────────────────────────────────────────────────────
        pnl.Controls.Add(CriarSecao("Sistema", marginTop: 20));

        _chkStartup.Text     = "Iniciar com o Windows";
        _chkStartup.AutoSize = true;
        _chkStartup.Margin   = new Padding(LBL, 4, 0, 4);
        pnl.Controls.Add(_chkStartup);

        _lblDbPath.AutoSize  = true;
        _lblDbPath.ForeColor = Color.Gray;
        _lblDbPath.Font      = new Font("Segoe UI", 8.5f);
        _lblDbPath.Margin    = new Padding(LBL, 0, 0, 16);
        pnl.Controls.Add(_lblDbPath);

        // ── Botões ──────────────────────────────────────────────────────────
        var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(LBL, 8, 0, 0) };

        _btnSalvar.Text      = "💾 Salvar";
        _btnSalvar.Width     = 110;
        _btnSalvar.Height    = 34;
        _btnSalvar.FlatStyle = FlatStyle.Flat;
        _btnSalvar.BackColor = Color.FromArgb(37, 99, 235);
        _btnSalvar.ForeColor = Color.White;
        _btnSalvar.Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnSalvar.Click    += (_, _) => Salvar();

        _btnColetar.Text      = "▶ Coletar Agora";
        _btnColetar.Width     = 140;
        _btnColetar.Height    = 34;
        _btnColetar.FlatStyle = FlatStyle.Flat;
        _btnColetar.BackColor = Color.FromArgb(16, 185, 129);
        _btnColetar.ForeColor = Color.White;
        _btnColetar.Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnColetar.Margin    = new Padding(10, 0, 0, 0);
        _btnColetar.Click    += async (_, _) => await _svc.ColetarAgora();

        btns.Controls.Add(_btnSalvar);
        btns.Controls.Add(_btnColetar);
        pnl.Controls.Add(btns);

        scroll.Controls.Add(pnl);
        Controls.Add(scroll);
    }

    // ── Helpers de layout ─────────────────────────────────────────────────────

    private static FlowLayoutPanel CriarLinha(string label, int lblWidth, Control campo)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize      = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin        = new Padding(0, 2, 0, 2),
        };
        var lbl = new Label
        {
            Text      = label,
            Width     = lblWidth,
            Height    = 26,
            TextAlign = ContentAlignment.MiddleRight,
            Font      = new Font("Segoe UI", 9f),
            Padding   = new Padding(0, 0, 8, 0),
        };
        row.Controls.Add(lbl);
        campo.Height = 26;
        row.Controls.Add(campo);
        return row;
    }

    private static TextBox CriarTxt(TextBox tb, int width, string? placeholder = null)
    {
        tb.Width           = width;
        tb.Font            = new Font("Segoe UI", 9f);
        if (placeholder != null) tb.PlaceholderText = placeholder;
        return tb;
    }

    private static TextBox CriarPw(TextBox tb, int width, string? placeholder = null)
    {
        tb.Width                 = width;
        tb.Font                  = new Font("Segoe UI", 9f);
        tb.UseSystemPasswordChar = true;
        if (placeholder != null) tb.PlaceholderText = placeholder;
        return tb;
    }

    private static Label CriarSecao(string text, int marginTop = 8)
    {
        return new Label
        {
            Text      = text,
            AutoSize  = true,
            Font      = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(37, 99, 235),
            Margin    = new Padding(0, marginTop, 0, 6),
        };
    }

    // ── Lógica ───────────────────────────────────────────────────────────────

    private void Carregar()
    {
        var c = _db.LerConfig();
        _txtUrl.Text         = c.MonitorUrl;
        _txtLogin.Text       = c.Login;
        _txtSenha.Text       = c.Senha;
        _txtAdminPw.Text         = c.AdminPassword;
        _txtBackupMonitorUrl.Text = c.BackupMonitorUrl;
        _numInterval.Value   = Math.Max(5, Math.Min(1440, c.IntervalMinutos));
        _txtDataInicio.Text  = c.DataInicio;
        _numRetencao.Value   = Math.Max(1, Math.Min(3650, c.RetencaoDias));
        _chkStartup.Checked  = c.IniciarComWindows;
        _lblDbPath.Text      = $"Banco local: {_db.DbPath}";
    }

    private void Salvar()
    {
        var c = new ConfigRecord(
            MonitorUrl:        _txtUrl.Text.Trim(),
            Login:             _txtLogin.Text.Trim(),
            Senha:             _txtSenha.Text,
            AdminPassword:     _txtAdminPw.Text,
            IntervalMinutos:   (int)_numInterval.Value,
            DataInicio:        _txtDataInicio.Text.Trim(),
            RetencaoDias:      (int)_numRetencao.Value,
            IniciarComWindows: _chkStartup.Checked,
            BackupMonitorUrl:  _txtBackupMonitorUrl.Text.Trim());
        _db.SalvarConfig(c);

        AtualizarStartup(c.IniciarComWindows);
        _svc.Configurar(c.IntervalMinutos);

        MessageBox.Show("Configurações salvas!", "Salvo", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task TestarConexao()
    {
        _lblTesteResult.ForeColor = Color.Gray;
        _lblTesteResult.Text      = "Testando...";
        _btnTestar.Enabled        = false;
        try
        {
            var ok = await _svc.TestarConexaoAsync(_txtUrl.Text.Trim(), _txtLogin.Text.Trim(), _txtSenha.Text);
            _lblTesteResult.ForeColor = ok ? Color.FromArgb(16, 185, 129) : Color.FromArgb(220, 38, 38);
            _lblTesteResult.Text      = ok ? "✓ Conexão OK" : "✗ Falha na autenticação";
        }
        finally { _btnTestar.Enabled = true; }
    }

    private static void AtualizarStartup(bool ativar)
    {
        const string regKey  = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string appName = "SqlXmlColetor";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(regKey, true);
            if (key == null) return;
            if (ativar)
                key.SetValue(appName, $"\"{Application.ExecutablePath}\" --minimized");
            else
                key.DeleteValue(appName, false);
        }
        catch { }
    }
}
