namespace SqlXmlColetor;

internal sealed class TabClientes : UserControl
{
    private readonly ColetorDb      _db;
    private readonly ColetorService _svc;

    // Grid
    private readonly DataGridView _grid         = new();
    private readonly Button       _btnAtualizar = new();
    private readonly Label        _lblInfo      = new();

    // Painel de config por cliente
    private readonly Panel          _pnlConfig      = new();
    private readonly Label          _lblNome        = new();
    private readonly Label          _lblCnpj        = new();
    private readonly DateTimePicker _dtpInicio      = new();
    private readonly DateTimePicker _dtpFim         = new();
    private readonly NumericUpDown  _numRetencao    = new();
    private readonly NumericUpDown  _numInterval    = new();
    private readonly Button         _btnSalvarCfg   = new();
    private readonly Button         _btnPadrao      = new();
    private readonly Button         _btnColetar     = new();
    private readonly Label          _lblMsg         = new();

    private string? _cnpjSelecionado;

    public TabClientes(ColetorDb db, ColetorService svc)
    {
        _db  = db;
        _svc = svc;
        ConstruirLayout();
        Recarregar();
    }

    private void ConstruirLayout()
    {
        // Barra superior
        var top = new Panel { Dock = DockStyle.Top, Height = 50, Padding = new Padding(12, 10, 12, 0) };
        _lblInfo.AutoSize  = true;
        _lblInfo.ForeColor = Color.FromArgb(80, 80, 80);
        _lblInfo.Font      = new Font("Segoe UI", 9f);
        _lblInfo.Location  = new Point(12, 15);
        _btnAtualizar.Text      = "↺  Atualizar";
        _btnAtualizar.AutoSize  = true;
        _btnAtualizar.Height    = 30;
        _btnAtualizar.FlatStyle = FlatStyle.Flat;
        _btnAtualizar.BackColor = Color.FromArgb(37, 99, 235);
        _btnAtualizar.ForeColor = Color.White;
        _btnAtualizar.Font      = new Font("Segoe UI", 9f);
        _btnAtualizar.Dock      = DockStyle.Right;
        _btnAtualizar.Click    += (_, _) => { _db.AtualizarContadores(); Recarregar(); };
        top.Controls.Add(_btnAtualizar);
        top.Controls.Add(_lblInfo);

        // Split: grid esquerda, painel de config direita
        // Panel2MinSize e SplitterDistance só podem ser definidos após o controle ter tamanho
        var split = new SplitContainer
        {
            Dock        = DockStyle.Fill,
            Orientation = Orientation.Vertical,
        };
        split.SizeChanged += (_, _) =>
        {
            if (split.Width > 400)
            {
                split.Panel1MinSize = 200;
                if (split.Panel2MinSize != 290) split.Panel2MinSize = 290;
                var alvo = split.Width - 300;
                if (alvo >= split.Panel1MinSize && alvo != split.SplitterDistance)
                    split.SplitterDistance = alvo;
            }
        };

        ConfigurarGrid();
        split.Panel1.Controls.Add(_grid);

        ConfigurarPainel();
        _pnlConfig.Dock = DockStyle.Fill;
        split.Panel2.Controls.Add(_pnlConfig);

        Controls.Add(split);
        Controls.Add(top);
    }

    private void ConfigurarGrid()
    {
        _grid.Dock                  = DockStyle.Fill;
        _grid.ReadOnly              = true;
        _grid.AutoSizeColumnsMode   = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.RowHeadersVisible     = false;
        _grid.SelectionMode         = DataGridViewSelectionMode.FullRowSelect;
        _grid.BackgroundColor       = Color.White;
        _grid.BorderStyle           = BorderStyle.None;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.ColumnHeadersHeight   = 34;
        _grid.RowTemplate.Height    = 30;
        _grid.GridColor             = Color.FromArgb(220, 220, 220);
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
        _grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(30, 30, 30);
        _grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);

        _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(50, 50, 50);
        _grid.ColumnHeadersDefaultCellStyle.Font      = new Font("Segoe UI", 9f, FontStyle.Bold);
        _grid.EnableHeadersVisualStyles               = false;

        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "CNPJ",         HeaderText = "CNPJ",          FillWeight = 20 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Nome",         HeaderText = "Nome",          FillWeight = 50 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "QtdXmls",      HeaderText = "XMLs",          FillWeight = 10 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "UltimaColeta", HeaderText = "Última Coleta", FillWeight = 20 });

        foreach (DataGridViewColumn c in _grid.Columns) c.SortMode = DataGridViewColumnSortMode.Programmatic;
        _grid.ColumnHeaderMouseClick += (_, e) =>
        {
            var nome = _grid.Columns[e.ColumnIndex].Name;
            if (_colOrdem == nome) _ordemDesc = !_ordemDesc; else { _colOrdem = nome; _ordemDesc = false; }
            Recarregar();
        };
        _grid.SelectionChanged += OnSelecaoMudou;
    }

    private void ConfigurarPainel()
    {
        _pnlConfig.Visible  = false;
        _pnlConfig.Padding  = new Padding(16, 12, 16, 16);
        _pnlConfig.BackColor = Color.FromArgb(248, 250, 252);

        var tbl = new TableLayoutPanel
        {
            Dock        = DockStyle.Top,
            AutoSize    = true,
            ColumnCount = 1,
            Padding     = new Padding(0),
        };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var lblTitulo = new Label
        {
            Text      = "Configuração do Cliente",
            AutoSize  = true,
            Font      = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(37, 99, 235),
            Margin    = new Padding(0, 0, 0, 6),
        };

        _lblNome.AutoSize  = true;
        _lblNome.Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _lblNome.ForeColor = Color.FromArgb(30, 30, 30);
        _lblNome.Margin    = new Padding(0, 0, 0, 2);

        _lblCnpj.AutoSize  = true;
        _lblCnpj.Font      = new Font("Segoe UI", 8.5f);
        _lblCnpj.ForeColor = Color.Gray;
        _lblCnpj.Margin    = new Padding(0, 0, 0, 10);

        var sep = new Panel { Height = 1, Dock = DockStyle.Top, BackColor = Color.FromArgb(220, 220, 220), Margin = new Padding(0, 0, 0, 10) };

        // DataInicio
        var lblIni = Rotulo("Data início da coleta:");
        _dtpInicio.Format       = DateTimePickerFormat.Custom;
        _dtpInicio.CustomFormat = "dd/MM/yyyy";
        _dtpInicio.Width        = 150;
        _dtpInicio.Value        = DateTime.Today.AddMonths(-3);
        _dtpInicio.Margin       = new Padding(0, 0, 0, 8);

        // DataFim
        var lblFim = Rotulo("Data fim da coleta:");
        _dtpFim.Format       = DateTimePickerFormat.Custom;
        _dtpFim.CustomFormat = "dd/MM/yyyy";
        _dtpFim.ShowCheckBox = true;
        _dtpFim.Checked      = false;
        _dtpFim.Width        = 150;
        _dtpFim.Value        = DateTime.Today;
        _dtpFim.Margin       = new Padding(0, 0, 0, 2);

        var lblFimHint = new Label
        {
            Text      = "desmarcado = hoje",
            AutoSize  = true,
            Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
            ForeColor = Color.FromArgb(100, 116, 139),
            Margin    = new Padding(0, 0, 0, 10),
        };

        // RetencaoDias
        var lblRet = Rotulo("Dias para apagar do banco online:");
        _numRetencao.Minimum = 1;
        _numRetencao.Maximum = 3650;
        _numRetencao.Value   = 15;
        _numRetencao.Width   = 70;
        _numRetencao.Margin  = new Padding(0, 0, 0, 8);

        // IntervalMinutos
        var lblInterval = Rotulo("Intervalo de coleta (minutos):");
        _numInterval.Minimum = 5;
        _numInterval.Maximum = 1440;
        _numInterval.Value   = 30;
        _numInterval.Width   = 70;
        _numInterval.Margin  = new Padding(0, 0, 0, 14);

        // Msg
        _lblMsg.AutoSize  = true;
        _lblMsg.Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic);
        _lblMsg.ForeColor = Color.Gray;
        _lblMsg.Margin    = new Padding(0, 4, 0, 0);

        // Botões
        EstiloBtn(_btnSalvarCfg, "Salvar para este cliente", Color.FromArgb(37, 99, 235));
        EstiloBtn(_btnPadrao,    "Usar padrão global",        Color.FromArgb(100, 116, 139));
        EstiloBtn(_btnColetar,   "Coletar agora",             Color.FromArgb(16, 185, 129));
        _btnSalvarCfg.Margin = new Padding(0, 0, 0, 4);
        _btnPadrao.Margin    = new Padding(0, 0, 0, 4);
        _btnColetar.Margin   = new Padding(0, 0, 0, 4);

        _btnSalvarCfg.Click += (_, _) => SalvarConfig();
        _btnPadrao.Click    += (_, _) => ResetarParaPadrao();
        _btnColetar.Click   += async (_, _) => await ColetarCliente();

        tbl.Controls.Add(lblTitulo);
        tbl.Controls.Add(_lblNome);
        tbl.Controls.Add(_lblCnpj);
        tbl.Controls.Add(sep);
        tbl.Controls.Add(lblIni);
        tbl.Controls.Add(_dtpInicio);
        tbl.Controls.Add(lblFim);
        tbl.Controls.Add(_dtpFim);
        tbl.Controls.Add(lblFimHint);
        tbl.Controls.Add(lblRet);
        tbl.Controls.Add(_numRetencao);
        tbl.Controls.Add(lblInterval);
        tbl.Controls.Add(_numInterval);
        tbl.Controls.Add(_btnSalvarCfg);
        tbl.Controls.Add(_btnPadrao);
        tbl.Controls.Add(_btnColetar);
        tbl.Controls.Add(_lblMsg);

        _pnlConfig.Controls.Add(tbl);
    }

    private static Label Rotulo(string texto) => new()
    {
        Text     = texto,
        AutoSize = true,
        Font     = new Font("Segoe UI", 9f),
        Margin   = new Padding(0, 0, 0, 2),
    };

    private static void EstiloBtn(Button btn, string texto, Color cor)
    {
        btn.Text      = texto;
        btn.Width     = 220;
        btn.Height    = 30;
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = cor;
        btn.ForeColor = Color.White;
        btn.Font      = new Font("Segoe UI", 9f);
    }

    // ── Eventos ───────────────────────────────────────────────────────────────

    private void OnSelecaoMudou(object? sender, EventArgs e)
    {
        if (_grid.SelectedRows.Count == 0)
        {
            _pnlConfig.Visible = false;
            _cnpjSelecionado   = null;
            return;
        }

        var row           = _grid.SelectedRows[0];
        var cnpjFormatado = row.Cells["CNPJ"].Value?.ToString() ?? "";
        var nome          = row.Cells["Nome"].Value?.ToString() ?? "";
        var cnpjNorm      = new string(cnpjFormatado.Where(char.IsDigit).ToArray());

        _cnpjSelecionado = cnpjNorm;
        _lblNome.Text    = nome;
        _lblCnpj.Text    = cnpjFormatado;

        var cfg = _db.LerClienteConfig(cnpjNorm);
        if (cfg != null)
        {
            CarregarDatas(cfg.DataInicio, cfg.DataFim, cfg.RetencaoDias, cfg.IntervalMinutos);
            MsgInfo("Config personalizada");
        }
        else
        {
            var global = _db.LerConfig();
            CarregarDatas(global.DataInicio, global.DataFim, global.RetencaoDias, global.IntervalMinutos);
            MsgNeutro("Usando padrão global");
        }

        _pnlConfig.Visible = true;
    }

    private void CarregarDatas(string dataInicio, string dataFim, int retencao, int intervalMinutos)
    {
        _dtpInicio.Value = !string.IsNullOrEmpty(dataInicio) && DateTime.TryParse(dataInicio, out var di)
            ? di : DateTime.Today.AddMonths(-3);

        if (!string.IsNullOrEmpty(dataFim) && DateTime.TryParse(dataFim, out var df))
        { _dtpFim.Checked = true; _dtpFim.Value = df; }
        else
        { _dtpFim.Checked = false; _dtpFim.Value = DateTime.Today; }

        _numRetencao.Value = Math.Max(1, Math.Min(3650, retencao));
        _numInterval.Value = Math.Max(5, Math.Min(1440, intervalMinutos > 0 ? intervalMinutos : 30));
    }

    // ── Ações ─────────────────────────────────────────────────────────────────

    private void SalvarConfig()
    {
        if (_cnpjSelecionado == null) return;
        _db.SalvarClienteConfig(new ClienteConfigRecord(
            _cnpjSelecionado,
            _dtpInicio.Value.ToString("yyyy-MM-dd"),
            _dtpFim.Checked ? _dtpFim.Value.ToString("yyyy-MM-dd") : "",
            (int)_numRetencao.Value,
            (int)_numInterval.Value));
        MsgOk("Salvo!");
    }

    private void ResetarParaPadrao()
    {
        if (_cnpjSelecionado == null) return;
        _db.ExcluirClienteConfig(_cnpjSelecionado);
        var global = _db.LerConfig();
        CarregarDatas(global.DataInicio, global.DataFim, global.RetencaoDias, global.IntervalMinutos);
        MsgNeutro("Redefinido para o padrão global");
    }

    private async Task ColetarCliente()
    {
        if (_cnpjSelecionado == null) return;
        _btnColetar.Enabled = false;
        MsgNeutro("Coletando...");
        try
        {
            var ini = _dtpInicio.Value;
            var fim = _dtpFim.Checked ? _dtpFim.Value : DateTime.Today;
            var total = await _svc.ColetarClienteAsync(_cnpjSelecionado, ini, fim);
            _db.AtualizarContadores();
            Recarregar();
            MsgOk($"{total} documento(s) coletado(s)");
        }
        catch (Exception ex)
        {
            MsgErro($"Erro: {ex.Message}");
        }
        finally { _btnColetar.Enabled = true; }
    }

    // ── Helpers de mensagem ───────────────────────────────────────────────────

    private void MsgOk(string txt)    { _lblMsg.ForeColor = Color.FromArgb(16, 185, 129);  _lblMsg.Text = txt; }
    private void MsgNeutro(string txt){ _lblMsg.ForeColor = Color.FromArgb(100, 116, 139); _lblMsg.Text = txt; }
    private void MsgErro(string txt)  { _lblMsg.ForeColor = Color.FromArgb(220, 38, 38);   _lblMsg.Text = txt; }
    private void MsgInfo(string txt)  { _lblMsg.ForeColor = Color.FromArgb(37, 99, 235);   _lblMsg.Text = txt; }

    // ── Recarregar ────────────────────────────────────────────────────────────

    private string _colOrdem = "";
    private bool   _ordemDesc;

    public void Recarregar()
    {
        var clientes = _db.ListarClientes();
        if (_colOrdem != "")
        {
            var ci  = new System.Globalization.CultureInfo("pt-BR").CompareInfo;
            var cmp = Comparer<string>.Create((a, b) => ci.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace));
            clientes = (_colOrdem switch
            {
                "CNPJ"         => _ordemDesc ? clientes.OrderByDescending(c => c.CNPJ, cmp)             : clientes.OrderBy(c => c.CNPJ, cmp),
                "Nome"         => _ordemDesc ? clientes.OrderByDescending(c => c.Nome, cmp)             : clientes.OrderBy(c => c.Nome, cmp),
                "QtdXmls"      => _ordemDesc ? clientes.OrderByDescending(c => c.QtdXmls)               : clientes.OrderBy(c => c.QtdXmls),
                _              => _ordemDesc ? clientes.OrderByDescending(c => c.UltimaColeta ?? "")    : clientes.OrderBy(c => c.UltimaColeta ?? "", StringComparer.Ordinal),
            }).ToList();
        }
        foreach (DataGridViewColumn c in _grid.Columns)
            c.HeaderCell.SortGlyphDirection = c.Name == _colOrdem
                ? (_ordemDesc ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
        _grid.Rows.Clear();
        foreach (var c in clientes)
        {
            var row = new DataGridViewRow();
            row.CreateCells(_grid, FormatCnpj(c.CNPJ), c.Nome, c.QtdXmls.ToString("N0"), FormatData(c.UltimaColeta));
            _grid.Rows.Add(row);
        }
        _lblInfo.Text = $"{clientes.Count} cliente(s) — {_db.ContarXmls():N0} documentos no banco local";

        if (_cnpjSelecionado != null)
        {
            foreach (DataGridViewRow r in _grid.Rows)
            {
                if (r.Cells["CNPJ"].Value?.ToString() == FormatCnpj(_cnpjSelecionado))
                { _grid.CurrentCell = r.Cells[0]; break; }
            }
        }
    }

    // ── Formatadores ─────────────────────────────────────────────────────────

    private static string FormatCnpj(string cnpj)
    {
        if (cnpj.Length == 14)
            return $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";
        return cnpj;
    }

    private static string FormatData(string? dt)
    {
        if (string.IsNullOrEmpty(dt)) return "-";
        return DateTime.TryParse(dt, out var d) ? d.ToString("dd/MM/yyyy HH:mm") : dt;
    }
}
