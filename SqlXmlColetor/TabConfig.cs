using Microsoft.Win32;
using System.IO;

namespace SqlXmlColetor;

internal sealed class TabConfig : UserControl
{
    private readonly ColetorDb      _db;
    private readonly ColetorService _svc;

    // Conexão
    private readonly TextBox _txtUrl     = new();
    private readonly TextBox _txtAdminPw = new();
    private readonly Button  _btnTestar  = new();
    private readonly Label   _lblResult  = new();

    // Coleta
    private readonly NumericUpDown  _numInterval   = new();
    private readonly DateTimePicker _dtpDataInicio = new();
    private readonly DateTimePicker _dtpDataFim    = new();
    private readonly NumericUpDown  _numRetencao   = new();
    private readonly TextBox        _txtPasta      = new();
    private readonly Button         _btnPasta      = new();

    // Sistema
    private readonly CheckBox _chkStartup = new();
    private readonly Button   _btnSalvar  = new();
    private readonly Button   _btnColetar = new();
    private readonly Button   _btnPausa   = new();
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
            FlowDirection = FlowDirection.TopDown,
            WrapContents  = false,
            AutoSize      = true,
            AutoSizeMode  = AutoSizeMode.GrowAndShrink,
            Padding       = new Padding(24, 16, 24, 24),
        };

        const int LBL = 230;
        const int FLD = 320;

        // ── Monitor Remoto ──────────────────────────────────────────────────
        pnl.Controls.Add(CriarSecao("Monitor Remoto (SqlBackup Monitor)"));

        pnl.Controls.Add(CriarLinha("URL do monitor:", LBL, CriarTxt(_txtUrl, FLD, "https://sqlbackup-monitor.onrender.com")));
        pnl.Controls.Add(CriarLinha("Admin Password:", LBL, CriarPw(_txtAdminPw, FLD)));

        // Botão testar
        _btnTestar.Text      = "Testar Conexão";
        _btnTestar.AutoSize  = true;
        _btnTestar.Height    = 30;
        _btnTestar.FlatStyle = FlatStyle.Flat;
        _btnTestar.BackColor = Color.FromArgb(100, 116, 139);
        _btnTestar.ForeColor = Color.White;
        _btnTestar.Font      = new Font("Segoe UI", 9f);
        _btnTestar.Click    += async (_, _) => await TestarConexao();
        _lblResult.AutoSize  = true;
        _lblResult.ForeColor = Color.Gray;
        _lblResult.Font      = new Font("Segoe UI", 9f);
        var testeRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(LBL, 0, 0, 8) };
        testeRow.Controls.Add(_btnTestar);
        testeRow.Controls.Add(new Panel { Width = 10, Height = 1 });
        testeRow.Controls.Add(_lblResult);
        pnl.Controls.Add(testeRow);

        // ── Configurações de Coleta ─────────────────────────────────────────
        pnl.Controls.Add(CriarSecao("Configurações de Coleta", marginTop: 20));

        _numInterval.Minimum = 5; _numInterval.Maximum = 1440; _numInterval.Value = 30; _numInterval.Width = 80;
        pnl.Controls.Add(CriarLinha("Intervalo de coleta (min):", LBL, _numInterval));

        // Data início — obrigatória
        _dtpDataInicio.Format       = DateTimePickerFormat.Custom;
        _dtpDataInicio.CustomFormat = "dd/MM/yyyy";
        _dtpDataInicio.Width        = 140;
        _dtpDataInicio.Value        = DateTime.Today.AddMonths(-3);
        pnl.Controls.Add(CriarLinha("Data início da coleta:", LBL, _dtpDataInicio));

        // Data fim — opcional; ShowCheckBox: desmarcado = hoje
        _dtpDataFim.Format       = DateTimePickerFormat.Custom;
        _dtpDataFim.CustomFormat = "dd/MM/yyyy";
        _dtpDataFim.Width        = 140;
        _dtpDataFim.ShowCheckBox = true;
        _dtpDataFim.Checked      = false;   // desmarcado = "hoje"
        _dtpDataFim.Value        = DateTime.Today;
        var rowFim = CriarLinha("Data fim da coleta:", LBL, _dtpDataFim);

        // legenda ao lado do picker
        var lblFimHint = new Label
        {
            Text      = "  (desmarcado = hoje)",
            AutoSize  = true,
            Height    = 26,
            ForeColor = Color.FromArgb(100, 116, 139),
            Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        rowFim.Controls.Add(lblFimHint);
        pnl.Controls.Add(rowFim);

        // Pasta de destino dos XMLs em disco
        _txtPasta.Width       = FLD - 36;
        _txtPasta.Font        = new Font("Segoe UI", 9f);
        _txtPasta.PlaceholderText = "Vazio = salvar apenas no banco local";
        _btnPasta.Text        = "...";
        _btnPasta.Width       = 30;
        _btnPasta.Height      = 26;
        _btnPasta.FlatStyle   = FlatStyle.Flat;
        _btnPasta.BackColor   = Color.FromArgb(226, 232, 240);
        _btnPasta.Font        = new Font("Segoe UI", 9f, FontStyle.Bold);
        _btnPasta.Margin      = new Padding(2, 0, 0, 0);
        _btnPasta.Click      += async (_, _) =>
        {
            _btnPasta.Enabled = false;
            try
            {
                var r = await PickFolderAsync(_txtPasta.Text, FindForm()?.Handle ?? IntPtr.Zero);
                if (r != null) _txtPasta.Text = r;
            }
            finally { _btnPasta.Enabled = true; }
        };
        var rowPasta = CriarLinha("Pasta destino dos XMLs:", LBL, _txtPasta);
        rowPasta.Controls.Add(_btnPasta);
        pnl.Controls.Add(rowPasta);

        pnl.Controls.Add(new Label
        {
            Text      = "Estrutura: {Pasta}\\{CNPJ}\\{NFC-e|NF-e}\\{AAAA-MM}\\{chave}.xml",
            AutoSize  = true,
            ForeColor = Color.FromArgb(100, 116, 139),
            Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
            Margin    = new Padding(LBL, 0, 0, 10),
        });

        _numRetencao.Minimum = 1; _numRetencao.Maximum = 3650; _numRetencao.Value = 15; _numRetencao.Width = 80;
        pnl.Controls.Add(CriarLinha("Dias para apagar XMLs do banco online:", LBL, _numRetencao));

        pnl.Controls.Add(new Label
        {
            Text      = "XMLs com data de emissão mais antiga que N dias serão apagados do banco online (Render).",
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

        _btnSalvar.Text      = "Salvar";
        _btnSalvar.Width     = 110;
        _btnSalvar.Height    = 34;
        _btnSalvar.FlatStyle = FlatStyle.Flat;
        _btnSalvar.BackColor = Color.FromArgb(37, 99, 235);
        _btnSalvar.ForeColor = Color.White;
        _btnSalvar.Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnSalvar.Click    += (_, _) => Salvar();

        _btnColetar.Text      = "Coletar Agora";
        _btnColetar.Width     = 140;
        _btnColetar.Height    = 34;
        _btnColetar.FlatStyle = FlatStyle.Flat;
        _btnColetar.BackColor = Color.FromArgb(16, 185, 129);
        _btnColetar.ForeColor = Color.White;
        _btnColetar.Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnColetar.Margin    = new Padding(10, 0, 0, 0);
        _btnColetar.Click    += async (_, _) => await _svc.ColetarAgora();

        _btnPausa.Text      = "⏸ Pausar coleta";
        _btnPausa.Width     = 170;
        _btnPausa.Height    = 34;
        _btnPausa.FlatStyle = FlatStyle.Flat;
        _btnPausa.BackColor = Color.FromArgb(75, 85, 99);
        _btnPausa.ForeColor = Color.White;
        _btnPausa.Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _btnPausa.Margin    = new Padding(10, 0, 0, 0);
        _btnPausa.Click    += async (_, _) =>
        {
            if (FindForm() is FormPrincipal f) await f.AlternarPausaAsync();
        };
        _svc.PausaChanged += () =>
        {
            try
            {
                BeginInvoke(() =>
                {
                    var p = _svc.ColetaPausada == true;
                    _btnPausa.Text      = p ? "▶ Liberar coleta" : "⏸ Pausar coleta";
                    _btnPausa.BackColor = p ? Color.FromArgb(192, 86, 33) : Color.FromArgb(75, 85, 99);
                });
            }
            catch { }
        };

        btns.Controls.Add(_btnSalvar);
        btns.Controls.Add(_btnColetar);
        btns.Controls.Add(_btnPausa);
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
        tb.Width = width;
        tb.Font  = new Font("Segoe UI", 9f);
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
        _txtUrl.Text       = c.MonitorUrl;
        _txtAdminPw.Text   = c.AdminPassword;
        _numInterval.Value = Math.Max(5, Math.Min(1440, c.IntervalMinutos));

        if (!string.IsNullOrWhiteSpace(c.DataInicio) && DateTime.TryParse(c.DataInicio, out var di))
            _dtpDataInicio.Value = di;
        else
            _dtpDataInicio.Value = DateTime.Today.AddMonths(-3);

        if (!string.IsNullOrWhiteSpace(c.DataFim) && DateTime.TryParse(c.DataFim, out var df))
        {
            _dtpDataFim.Checked = true;
            _dtpDataFim.Value   = df;
        }
        else
        {
            _dtpDataFim.Checked = false;
            _dtpDataFim.Value   = DateTime.Today;
        }

        _numRetencao.Value  = Math.Max(1, Math.Min(3650, c.RetencaoDias));
        _txtPasta.Text      = c.PastaDestino;
        _chkStartup.Checked = c.IniciarComWindows;
        _lblDbPath.Text     = $"Banco local: {_db.DbPath}";
    }

    private void Salvar()
    {
        var novaPasta = _txtPasta.Text.Trim();
        var c = new ConfigRecord(
            MonitorUrl:        _txtUrl.Text.Trim(),
            AdminPassword:     _txtAdminPw.Text,
            IntervalMinutos:   (int)_numInterval.Value,
            DataInicio:        _dtpDataInicio.Value.ToString("yyyy-MM-dd"),
            DataFim:           _dtpDataFim.Checked ? _dtpDataFim.Value.ToString("yyyy-MM-dd") : "",
            RetencaoDias:      (int)_numRetencao.Value,
            IniciarComWindows: _chkStartup.Checked,
            PastaDestino:      novaPasta);
        _db.SalvarConfig(c);

        bool migrou = !string.IsNullOrWhiteSpace(novaPasta) && _db.MigrarDB(novaPasta);

        AtualizarStartup(c.IniciarComWindows);
        _svc.Configurar(c.IntervalMinutos);

        if (migrou)
            MessageBox.Show(
                $"Configurações salvas!\n\nO banco de dados foi copiado para:\n{novaPasta}\\xmlcoletor.db\n\nReinicie o aplicativo para usar o novo local.",
                "Banco migrado", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else
            MessageBox.Show("Configurações salvas!", "Salvo", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public Action? ClientesSincronizados { get; set; }

    private async Task TestarConexao()
    {
        _lblResult.ForeColor = Color.Gray;
        _lblResult.Text      = "Testando...";
        _btnTestar.Enabled   = false;
        try
        {
            var url = _txtUrl.Text.Trim();
            var pw  = _txtAdminPw.Text;
            var ok  = await _svc.TestarConexaoAsync(url, pw);
            if (!ok)
            {
                _lblResult.ForeColor = Color.FromArgb(220, 38, 38);
                _lblResult.Text      = "Falha — verifique URL e Admin Password";
                return;
            }

            _lblResult.ForeColor = Color.Gray;
            _lblResult.Text      = "Conexão OK — importando clientes...";

            var clientes = await _svc.BuscarClientesMonitorAsync(url, pw);
            int novos    = clientes.Count > 0 ? _db.SincronizarClientesExternos(clientes) : 0;

            _lblResult.ForeColor = Color.FromArgb(16, 185, 129);
            _lblResult.Text = clientes.Count > 0
                ? $"Conexão OK — {clientes.Count} cliente{(clientes.Count != 1 ? "s" : "")} no monitor, {novos} novo{(novos != 1 ? "s" : "")} importado{(novos != 1 ? "s" : "")}"
                : "Conexão OK";

            if (novos > 0)
                ClientesSincronizados?.Invoke();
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

    // Roda OpenFileDialog em thread STA separada para não travar a UI
    private static Task<string?> PickFolderAsync(string initialPath, IntPtr ownerHandle)
    {
        var tcs = new TaskCompletionSource<string?>();
        var t = new Thread(() =>
        {
            try
            {
                using var dlg = new FolderBrowserDialog
                {
                    Description         = "Selecione a pasta onde os XMLs serão salvos",
                    ShowNewFolderButton = true,
                    SelectedPath        = Directory.Exists(initialPath) ? initialPath : "",
                };
                IWin32Window? owner = ownerHandle != IntPtr.Zero ? new HwndWrapper(ownerHandle) : null;
                tcs.SetResult(dlg.ShowDialog(owner) == DialogResult.OK ? dlg.SelectedPath : null);
            }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    private sealed class HwndWrapper : IWin32Window
    {
        public HwndWrapper(IntPtr h) => Handle = h;
        public IntPtr Handle { get; }
    }
}
