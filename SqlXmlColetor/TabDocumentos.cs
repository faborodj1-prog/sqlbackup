using System.IO.Compression;
using System.Text;

namespace SqlXmlColetor;

internal sealed class TabDocumentos : UserControl
{
    private readonly ColetorDb    _db;
    private readonly DataGridView _grid      = new();
    private readonly ComboBox     _cmbCliente = new();
    private readonly ComboBox     _cmbTipo    = new();
    private readonly ComboBox     _cmbStatus  = new();
    private readonly ComboBox     _cmbMes     = new();
    private readonly ComboBox     _cmbAno     = new();
    private readonly Button       _btnBuscar  = new();
    private readonly Button       _btnBaixar  = new();
    private readonly Button       _btnBaixarZip = new();
    private readonly Label        _lblInfo    = new();
    private readonly TextBox      _txtBusca   = new();
    private readonly DateTimePicker _dtColDe  = new() { Format = DateTimePickerFormat.Short, ShowCheckBox = true, Checked = false, Width = 112 };
    private readonly DateTimePicker _dtColAte = new() { Format = DateTimePickerFormat.Short, ShowCheckBox = true, Checked = false, Width = 112 };
    private readonly System.Windows.Forms.Timer _tBusca = new() { Interval = 350 };

    private List<XmlRecord> _resultados = new();
    private string _colOrdem = "";
    private bool   _ordemDesc;

    public TabDocumentos(ColetorDb db)
    {
        _db = db;
        ConstruirLayout();
    }

    private void ConstruirLayout()
    {
        var filterBar = new FlowLayoutPanel
        {
            Dock        = DockStyle.Top,
            Height      = 56,
            Padding     = new Padding(10, 8, 10, 4),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };

        // Cliente
        filterBar.Controls.Add(CriarLabel("Cliente:"));
        _cmbCliente.Width    = 200;
        _cmbCliente.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbCliente.Items.Add("(Todos)");
        _cmbCliente.SelectedIndex = 0;
        filterBar.Controls.Add(_cmbCliente);
        filterBar.Controls.Add(new Panel { Width = 8, Height = 1 });

        // Tipo
        filterBar.Controls.Add(CriarLabel("Tipo:"));
        _cmbTipo.Width    = 90;
        _cmbTipo.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbTipo.Items.AddRange(["(Todos)", "NFC-e", "NF-e"]);
        _cmbTipo.SelectedIndex = 0;
        filterBar.Controls.Add(_cmbTipo);
        filterBar.Controls.Add(new Panel { Width = 8, Height = 1 });

        // Status
        filterBar.Controls.Add(CriarLabel("Status:"));
        _cmbStatus.Width    = 110;
        _cmbStatus.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbStatus.Items.AddRange(["(Todos)", "Autorizado", "Cancelado"]);
        _cmbStatus.SelectedIndex = 0;
        filterBar.Controls.Add(_cmbStatus);
        filterBar.Controls.Add(new Panel { Width = 8, Height = 1 });

        // Mês
        filterBar.Controls.Add(CriarLabel("Mês:"));
        _cmbMes.Width    = 70;
        _cmbMes.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMes.Items.Add("(Todos)");
        for (int m = 1; m <= 12; m++) _cmbMes.Items.Add(m.ToString("D2"));
        _cmbMes.SelectedIndex = 0;
        filterBar.Controls.Add(_cmbMes);
        filterBar.Controls.Add(new Panel { Width = 8, Height = 1 });

        // Ano
        filterBar.Controls.Add(CriarLabel("Ano:"));
        _cmbAno.Width    = 75;
        _cmbAno.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbAno.Items.Add("(Todos)");
        for (int a = DateTime.Now.Year; a >= DateTime.Now.Year - 3; a--) _cmbAno.Items.Add(a.ToString());
        _cmbAno.SelectedIndex = 0;
        filterBar.Controls.Add(_cmbAno);
        filterBar.Controls.Add(new Panel { Width = 12, Height = 1 });

        // Buscar
        _btnBuscar.Text      = "Buscar";
        _btnBuscar.Width     = 80;
        _btnBuscar.Height    = 28;
        _btnBuscar.FlatStyle = FlatStyle.Flat;
        _btnBuscar.BackColor = Color.FromArgb(37, 99, 235);
        _btnBuscar.ForeColor = Color.White;
        _btnBuscar.Font      = new Font("Segoe UI", 9f);
        _btnBuscar.Click    += (_, _) => Buscar();
        filterBar.Controls.Add(_btnBuscar);

        // Barra de ações
        var actBar = new Panel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(10, 6, 10, 0) };
        _lblInfo.AutoSize  = true;
        _lblInfo.ForeColor = Color.FromArgb(80, 80, 80);
        _lblInfo.Font      = new Font("Segoe UI", 9f);
        _lblInfo.Location  = new Point(12, 12);

        _btnBaixarZip.Text      = "⬇ Baixar selecionados (ZIP)";
        _btnBaixarZip.AutoSize  = true;
        _btnBaixarZip.Height    = 30;
        _btnBaixarZip.FlatStyle = FlatStyle.Flat;
        _btnBaixarZip.BackColor = Color.FromArgb(16, 185, 129);
        _btnBaixarZip.ForeColor = Color.White;
        _btnBaixarZip.Font      = new Font("Segoe UI", 9f);
        _btnBaixarZip.Dock      = DockStyle.Right;
        _btnBaixarZip.Click    += (_, _) => BaixarZip();
        _btnBaixarZip.Visible  = false;

        _btnBaixar.Text      = "⬇ Baixar XML";
        _btnBaixar.AutoSize  = true;
        _btnBaixar.Height    = 30;
        _btnBaixar.FlatStyle = FlatStyle.Flat;
        _btnBaixar.BackColor = Color.FromArgb(37, 99, 235);
        _btnBaixar.ForeColor = Color.White;
        _btnBaixar.Font      = new Font("Segoe UI", 9f);
        _btnBaixar.Dock      = DockStyle.Right;
        _btnBaixar.Click    += (_, _) => BaixarXml();
        _btnBaixar.Visible  = false;

        actBar.Controls.Add(_btnBaixarZip);
        actBar.Controls.Add(_btnBaixar);
        actBar.Controls.Add(_lblInfo);

        // Grid
        _grid.Dock                  = DockStyle.Fill;
        _grid.ReadOnly              = true;
        _grid.MultiSelect           = true;
        _grid.AutoSizeColumnsMode   = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.RowHeadersVisible     = false;
        _grid.SelectionMode         = DataGridViewSelectionMode.FullRowSelect;
        _grid.BackgroundColor       = Color.White;
        _grid.BorderStyle           = BorderStyle.None;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.ColumnHeadersHeight   = 34;
        _grid.RowTemplate.Height    = 28;
        _grid.GridColor             = Color.FromArgb(220, 220, 220);
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
        _grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(30, 30, 30);
        _grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        EstiloHeader(_grid);

        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Chave",    HeaderText = "Chave (44 dígitos)",  FillWeight = 25 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Cliente",  HeaderText = "Cliente",             FillWeight = 30 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Emissor",  HeaderText = "Emissor",             FillWeight = 24 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Tipo",     HeaderText = "Tipo",                FillWeight = 8  });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status",   HeaderText = "Status",              FillWeight = 10 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Numero",   HeaderText = "Nº",                  FillWeight = 7  });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Data",     HeaderText = "Data Emissão",        FillWeight = 12 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Coletado", HeaderText = "XML baixado em",         FillWeight = 13 });

        foreach (DataGridViewColumn c in _grid.Columns) c.SortMode = DataGridViewColumnSortMode.Programmatic;
        _grid.ColumnHeaderMouseClick += (_, e) => OrdenarPor(_grid.Columns[e.ColumnIndex].Name);
        _grid.SelectionChanged += (_, _) => AtualizarBotoes();
        _grid.CellDoubleClick  += (_, e) => { if (e.RowIndex >= 0) BaixarXml(); };

        // Pesquisa livre: nome ou CNPJ do cliente OU do emissor (sem acento / caixa)
        var searchBar = new Panel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(10, 8, 10, 0) };
        var lblBusca = CriarLabel("Pesquisar:");
        lblBusca.Location = new Point(10, 12);
        _txtBusca.Location        = new Point(80, 8);
        _txtBusca.Width           = 380;
        _txtBusca.PlaceholderText = "Nome ou CNPJ do cliente ou do emissor";
        _tBusca.Tick     += (_, _) => { _tBusca.Stop(); Buscar(); };
        _txtBusca.TextChanged += (_, _) => { _tBusca.Stop(); _tBusca.Start(); };
        _txtBusca.KeyDown     += (_, e) => { if (e.KeyCode == Keys.Enter) { _tBusca.Stop(); Buscar(); e.SuppressKeyPress = true; } };
        var btnRel = new Button
        {
            Text = "📊 Relatórios", Width = 120, Height = 26, Location = new Point(480, 7),
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(55, 48, 163), ForeColor = Color.White, Font = new Font("Segoe UI", 9f),
        };
        btnRel.Click += (_, _) => JanelaWeb.AbrirRelatorios();
        // Filtro pela data da coleta (quando o Coletor baixou o documento) — marque a caixinha para ativar
        var lblCol = CriarLabel("XML baixado de:"); lblCol.Location = new Point(600, 12);
        _dtColDe.Location  = new Point(705, 8);
        var lblAte = CriarLabel("até:");         lblAte.Location = new Point(825, 12);
        _dtColAte.Location = new Point(855, 8);
        _dtColDe.ValueChanged  += (_, _) => Buscar();
        _dtColAte.ValueChanged += (_, _) => Buscar();
        searchBar.Controls.Add(lblCol); searchBar.Controls.Add(_dtColDe);
        searchBar.Controls.Add(lblAte); searchBar.Controls.Add(_dtColAte);
        searchBar.Controls.Add(lblBusca);
        searchBar.Controls.Add(_txtBusca);
        searchBar.Controls.Add(btnRel);

        Controls.Add(_grid);
        Controls.Add(actBar);
        Controls.Add(filterBar);
        Controls.Add(searchBar);
    }

    public void RecarregarFiltros()
    {
        // Atualiza lista de clientes no combo
        var selecionado = _cmbCliente.SelectedItem?.ToString();
        _cmbCliente.Items.Clear();
        _cmbCliente.Items.Add("(Todos)");

        var clientes = _db.ListarClientes();
        foreach (var c in clientes)
            _cmbCliente.Items.Add($"{FormatCnpj(c.CNPJ)} — {c.Nome}");

        _cmbCliente.SelectedIndex = 0;
        if (!string.IsNullOrEmpty(selecionado) && selecionado != "(Todos)")
        {
            var idx = _cmbCliente.Items.Cast<string>().ToList().IndexOf(selecionado);
            if (idx >= 0) _cmbCliente.SelectedIndex = idx;
        }
        Buscar();
    }

    private void Buscar()
    {
        var cnpj   = ObterCnpjSelecionado();
        var tipo   = _cmbTipo.SelectedItem?.ToString()   is "(Todos)" or null ? null : _cmbTipo.SelectedItem?.ToString();
        var status = _cmbStatus.SelectedItem?.ToString() is "(Todos)" or null ? null : _cmbStatus.SelectedItem?.ToString();
        int? mes   = _cmbMes.SelectedItem?.ToString() is "(Todos)" or null ? null : int.Parse(_cmbMes.SelectedItem!.ToString()!);
        int? ano   = _cmbAno.SelectedItem?.ToString() is "(Todos)" or null ? null : int.Parse(_cmbAno.SelectedItem!.ToString()!);

        _resultados = _db.BuscarXmls(cnpj, tipo, status, mes, ano, 1000, null,
                                     string.IsNullOrWhiteSpace(_txtBusca.Text) ? null : _txtBusca.Text,
                                     null, null,
                                     _dtColDe.Checked  ? _dtColDe.Value.ToString("yyyy-MM-dd")  : null,
                                     _dtColAte.Checked ? _dtColAte.Value.ToString("yyyy-MM-dd") : null);
        Preencher();
    }

    private void OrdenarPor(string coluna)
    {
        if (_colOrdem == coluna) _ordemDesc = !_ordemDesc; else { _colOrdem = coluna; _ordemDesc = false; }
        Preencher();
    }

    /// <summary>Ordena a lista (mantém o índice linha→registro usado pelos botões de baixar) e redesenha a grade.</summary>
    private void Preencher()
    {
        if (_colOrdem != "")
        {
            var ci  = new System.Globalization.CultureInfo("pt-BR").CompareInfo;
            var cmp = Comparer<string>.Create((a, b) => ci.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace));
            Func<XmlRecord, string>? txt = _colOrdem switch
            {
                "Chave"   => x => x.Chave,
                "Cliente" => x => x.ClienteNome,
                "Emissor" => x => x.EmissorNome,
                "Tipo"    => x => x.Tipo,
                "Status"  => x => x.Status,
                "Data"    => x => x.DataEmissao ?? "",
                "Coletado"=> x => x.XmlBaixadoEm ?? "",
                _         => null,
            };
            _resultados = txt != null
                ? (_ordemDesc ? _resultados.OrderByDescending(txt, cmp) : _resultados.OrderBy(txt, cmp)).ToList()
                : (_ordemDesc ? _resultados.OrderByDescending(x => x.Numero ?? int.MinValue) : _resultados.OrderBy(x => x.Numero ?? int.MaxValue)).ToList();
        }
        foreach (DataGridViewColumn c in _grid.Columns)
            c.HeaderCell.SortGlyphDirection = c.Name == _colOrdem
                ? (_ordemDesc ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;

        _grid.Rows.Clear();
        foreach (var x in _resultados)
        {
            var row = new DataGridViewRow();
            row.CreateCells(_grid,
                x.Chave,
                x.ClienteNome,
                x.EmissorNome,
                x.Tipo,
                x.Status,
                x.Numero?.ToString() ?? "",
                x.DataEmissao ?? "",
                DateTime.TryParse(x.XmlBaixadoEm, out var d) ? d.ToString("dd/MM/yyyy HH:mm") : "sem arquivo");
            if (x.Status == "Cancelado")
                row.DefaultCellStyle.ForeColor = Color.FromArgb(180, 50, 50);
            _grid.Rows.Add(row);
        }

        _lblInfo.Text = $"{_resultados.Count:N0} documento(s) encontrado(s)";
        AtualizarBotoes();
    }

    private void AtualizarBotoes()
    {
        _btnBaixar.Visible    = _grid.SelectedRows.Count == 1;
        _btnBaixarZip.Visible = _grid.SelectedRows.Count > 1;
    }

    private void BaixarXml()
    {
        if (_grid.SelectedRows.Count == 0) return;
        var idx   = _grid.SelectedRows[0].Index;
        if (idx < 0 || idx >= _resultados.Count) return;
        var x     = _resultados[idx];
        var xml   = x.Status == "Cancelado" ? (x.XmlCancelamento ?? x.XmlAutorizado) : x.XmlAutorizado;

        if (string.IsNullOrEmpty(xml))
        {
            MessageBox.Show("XML não disponível localmente. Aguarde a próxima coleta.", "XML indisponível",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var tipo = x.Tipo.Replace("-", "").ToLower();
        using var dlg = new SaveFileDialog
        {
            FileName  = $"{tipo}_{x.Chave}.xml",
            Filter    = "Arquivo XML|*.xml",
            Title     = "Salvar XML",
        };
        if (dlg.ShowDialog() == DialogResult.OK)
            File.WriteAllText(dlg.FileName, xml, Encoding.UTF8);
    }

    private void BaixarZip()
    {
        var selecionados = _grid.SelectedRows.Cast<DataGridViewRow>()
            .Select(r => r.Index).Where(i => i >= 0 && i < _resultados.Count)
            .Select(i => _resultados[i]).ToList();

        if (selecionados.Count == 0) return;

        using var dlg = new SaveFileDialog
        {
            FileName  = $"xmls_{DateTime.Now:yyyyMMdd_HHmm}.zip",
            Filter    = "Arquivo ZIP|*.zip",
            Title     = "Salvar XMLs como ZIP",
        };
        if (dlg.ShowDialog() != DialogResult.OK) return;

        using var fs  = File.Create(dlg.FileName);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var x in selecionados)
        {
            var xml  = x.Status == "Cancelado" ? (x.XmlCancelamento ?? x.XmlAutorizado) : x.XmlAutorizado;
            if (string.IsNullOrEmpty(xml)) continue;
            var tipo = x.Tipo.Replace("-", "").ToLower();
            var e    = zip.CreateEntry($"{tipo}_{x.Chave}.xml");
            using var s = e.Open();
            s.Write(Encoding.UTF8.GetBytes(xml));
        }
        MessageBox.Show($"{selecionados.Count} XMLs salvos em:\n{dlg.FileName}", "ZIP criado",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private string? ObterCnpjSelecionado()
    {
        var s = _cmbCliente.SelectedItem?.ToString();
        if (string.IsNullOrEmpty(s) || s == "(Todos)") return null;
        // Formato: "12.345.678/0001-90 — Nome" → extrai CNPJ
        var parts = s.Split(" — ", 2);
        if (parts.Length == 0) return null;
        return new string(parts[0].Where(char.IsDigit).ToArray());
    }

    private static Label CriarLabel(string text) => new Label
    {
        Text      = text,
        AutoSize  = true,
        TextAlign = ContentAlignment.MiddleLeft,
        Font      = new Font("Segoe UI", 9f),
        Margin    = new Padding(0, 0, 2, 0),
        Height    = 28,
    };

    private static string FormatCnpj(string cnpj)
    {
        if (cnpj.Length == 14)
            return $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";
        return cnpj;
    }

    private static void EstiloHeader(DataGridView g)
    {
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
        g.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(50, 50, 50);
        g.ColumnHeadersDefaultCellStyle.Font      = new Font("Segoe UI", 9f, FontStyle.Bold);
        g.EnableHeadersVisualStyles               = false;
    }
}
