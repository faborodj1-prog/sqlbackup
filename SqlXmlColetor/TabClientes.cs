namespace SqlXmlColetor;

internal sealed class TabClientes : UserControl
{
    private readonly ColetorDb    _db;
    private readonly DataGridView _grid  = new();
    private readonly Button       _btnAtualizar = new();
    private readonly Label        _lblInfo      = new();

    public TabClientes(ColetorDb db)
    {
        _db = db;
        ConstruirLayout();
        Recarregar();
    }

    private void ConstruirLayout()
    {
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
        _btnAtualizar.Font      = new Font("Segoe UI", 9f, FontStyle.Regular);
        _btnAtualizar.Dock      = DockStyle.Right;
        _btnAtualizar.Click    += (_, _) => { _db.AtualizarContadores(); Recarregar(); };
        top.Controls.Add(_btnAtualizar);
        top.Controls.Add(_lblInfo);

        // Grid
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
        EstiloHeader(_grid);

        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "CNPJ",        HeaderText = "CNPJ",           FillWeight = 15 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Nome",        HeaderText = "Nome",           FillWeight = 50 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "QtdXmls",     HeaderText = "XMLs",           FillWeight = 10 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "UltimaColeta",HeaderText = "Última Coleta",  FillWeight = 25 });

        Controls.Add(_grid);
        Controls.Add(top);
    }

    public void Recarregar()
    {
        var clientes = _db.ListarClientes();
        _grid.Rows.Clear();
        foreach (var c in clientes)
        {
            var row = new DataGridViewRow();
            row.CreateCells(_grid, FormatCnpj(c.CNPJ), c.Nome, c.QtdXmls.ToString("N0"), FormatData(c.UltimaColeta));
            _grid.Rows.Add(row);
        }
        _lblInfo.Text = $"{clientes.Count} cliente(s) — {_db.ContarXmls():N0} documentos no banco local";
    }

    private static void EstiloHeader(DataGridView g)
    {
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
        g.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(50, 50, 50);
        g.ColumnHeadersDefaultCellStyle.Font      = new Font("Segoe UI", 9f, FontStyle.Bold);
        g.EnableHeadersVisualStyles               = false;
    }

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
