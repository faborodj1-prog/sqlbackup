using Microsoft.Data.SqlClient;

namespace SqlBackupConfig
{
    public class TabConexao : UserControl
    {
        private TextBox txtDbName     = new();
        private TextBox txtInstance   = new();
        private TextBox txtPorta      = new();
        private TextBox txtUsuario    = new();
        private TextBox txtSenha      = new();
        private Button  btnTestar     = new();
        private Panel   painelStatus    = new();
        private Label   lblStatusIcon   = new();
        private Label   lblStatusMsg    = new();
        private Label   lblClienteInfo  = new();

        // Disparado após qualquer teste (manual ou automático)
        // Parâmetros: (ok, versaoSQL, clienteInfo)
        public event Action<bool, string, string>? ConexaoTestada;

        public TabConexao()
        {
            Dock = DockStyle.Fill;
            BuildLayout();
        }

        private void BuildLayout()
        {
            // ── Painel com scroll que ocupa toda a aba ────────────────
            var scroll = new Panel
            {
                Dock       = DockStyle.Fill,
                AutoScroll = true,
                Padding    = new Padding(16, 12, 16, 12),
            };

            var layout = new TableLayoutPanel
            {
                ColumnCount  = 2,
                AutoSize     = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding      = new Padding(0),
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));

            // ── Título ───────────────────────────────────────────────
            var titulo = new Label
            {
                Text      = "Configuração do Banco de Dados",
                Font      = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 16),
            };
            layout.Controls.Add(titulo, 0, 0);
            layout.SetColumnSpan(titulo, 2);

            // ── Campos de conexão ────────────────────────────────────
            txtDbName   = Campo("food");
            txtInstance = Campo(@"localhost\sqlexpress");
            txtPorta    = Campo("1433");

            AdicionarLinha(layout, 1, "Nome do Banco:", txtDbName);
            AdicionarLinha(layout, 2, "Instância:",     txtInstance);
            AdicionarLinha(layout, 3, "Porta:",         txtPorta);

            // ── Separador Autenticação ───────────────────────────────
            var lblAuth = new Label
            {
                Text      = "Autenticação SQL Server",
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Margin    = new Padding(0, 14, 0, 2),
            };
            layout.Controls.Add(lblAuth, 0, 4);
            layout.SetColumnSpan(lblAuth, 2);

            var linha = new Panel
            {
                Height    = 1,
                BackColor = Color.FromArgb(210, 210, 210),
                Dock      = DockStyle.Fill,
                Margin    = new Padding(0, 0, 0, 6),
            };
            layout.Controls.Add(linha, 0, 5);
            layout.SetColumnSpan(linha, 2);

            // ── Usuário e Senha ──────────────────────────────────────
            txtUsuario = Campo("");
            txtSenha   = new TextBox
            {
                Dock         = DockStyle.Fill,
                Margin       = new Padding(0, 5, 0, 5),
                Height       = 26,
                Font         = new Font("Segoe UI", 9.5f),
                PasswordChar = '●',
            };

            AdicionarLinha(layout, 6, "Usuário:", txtUsuario);
            AdicionarLinha(layout, 7, "Senha:",   txtSenha);

            // ── Botão Testar ─────────────────────────────────────────
            layout.Controls.Add(new Label(), 0, 8);

            btnTestar = new Button
            {
                Text      = "🔌  Testar Conexão",
                Width     = 160,
                Height    = 34,
                BackColor = Color.FromArgb(0, 150, 136),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 10, 0, 6),
            };
            btnTestar.FlatAppearance.BorderSize = 0;
            btnTestar.Click += BtnTestar_Click;
            layout.Controls.Add(btnTestar, 1, 8);

            // ── Painel de Status ─────────────────────────────────────
            painelStatus = new Panel
            {
                Width       = 400,
                Height      = 42,
                BackColor   = Color.FromArgb(245, 245, 245),
                BorderStyle = BorderStyle.None,
                Visible     = false,
                Margin      = new Padding(0, 4, 0, 0),
            };

            lblStatusIcon = new Label
            {
                Location = new Point(10, 10),
                Size     = new Size(22, 22),
                Font     = new Font("Segoe UI", 12f),
                Text     = "•",
            };

            lblStatusMsg = new Label
            {
                Location  = new Point(36, 12),
                AutoSize  = true,
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = Color.DimGray,
            };

            lblClienteInfo = new Label
            {
                Location  = new Point(36, 30),
                AutoSize  = true,
                Font      = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 100, 60),
                Visible   = false,
            };

            painelStatus.Controls.Add(lblStatusIcon);
            painelStatus.Controls.Add(lblStatusMsg);
            painelStatus.Controls.Add(lblClienteInfo);

            layout.Controls.Add(new Label(), 0, 9);
            layout.Controls.Add(painelStatus, 1, 9);

            scroll.Controls.Add(layout);
            Controls.Add(scroll);
        }

        // ── Carregar / Salvar ────────────────────────────────────────
        public void Carregar(BackupSection cfg)
        {
            txtDbName.Text   = cfg.DbName;
            txtInstance.Text = cfg.Instance;
            txtPorta.Text    = cfg.Porta.ToString();
            txtUsuario.Text  = cfg.Usuario;
            txtSenha.Text    = cfg.Senha;
        }

        public void Salvar(BackupSection cfg)
        {
            cfg.DbName   = txtDbName.Text.Trim();
            cfg.Instance = txtInstance.Text.Trim();
            cfg.Porta    = int.TryParse(txtPorta.Text, out int p) ? p : 1433;
            cfg.Usuario  = txtUsuario.Text.Trim();
            cfg.Senha    = txtSenha.Text;
        }

        public bool Validar()
        {
            if (string.IsNullOrWhiteSpace(txtDbName.Text))
            { Erro("Informe o nome do banco de dados."); return false; }
            if (string.IsNullOrWhiteSpace(txtInstance.Text))
            { Erro("Informe a instância do SQL Server."); return false; }
            if (string.IsNullOrWhiteSpace(txtUsuario.Text))
            { Erro("Informe o usuário do SQL Server."); return false; }
            return true;
        }

        // ── Auto-teste chamado pelo FormConfig ao abrir ──────────────
        public void TestarConexaoAuto() => BtnTestar_Click(null, EventArgs.Empty);

        // ── Testar Conexão ───────────────────────────────────────────
        private void BtnTestar_Click(object? s, EventArgs e)
        {
            SetStatus("⏳", "Conectando...", Color.DimGray);
            btnTestar.Enabled = false;

            var connStr = MontarConnectionString();

            Task.Run(() =>
            {
                string msg;
                string clienteInfo = "";
                bool ok = false;
                try
                {
                    using var conn = new SqlConnection(connStr);
                    conn.Open();
                    using var cmd = new SqlCommand("SELECT @@VERSION", conn);
                    var ver = cmd.ExecuteScalar()?.ToString() ?? "";
                    msg = ver.Split('\n')[0].Trim();
                    ok  = true;

                    // Busca CNPJ e nome da empresa na tabela padrão do sistema
                    try
                    {
                        using var cmdCliente = new SqlCommand(
                            "SELECT TOP 1 ISNULL(cnpj,'') cnpj, ISNULL(cpf,'') cpf, " +
                            "ISNULL(razaoSocial,'') razao, ISNULL(nomeCompleto,'') nome " +
                            "FROM TOTAL_CLIENTE_INFO", conn);
                        using var rdr = cmdCliente.ExecuteReader();
                        if (rdr.Read())
                        {
                            var cnpj  = rdr.GetString(0);
                            var cpf   = rdr.GetString(1);
                            var razao = rdr.GetString(2);
                            var nome  = rdr.GetString(3);

                            var doc   = !string.IsNullOrWhiteSpace(cnpj)  ? $"CNPJ: {cnpj}"
                                      : !string.IsNullOrWhiteSpace(cpf)   ? $"CPF: {cpf}" : "";
                            var nome2 = !string.IsNullOrWhiteSpace(razao) ? razao
                                      : !string.IsNullOrWhiteSpace(nome)  ? nome : "";

                            clienteInfo = string.Join("   ",
                                new[] { doc, nome2 }.Where(x => !string.IsNullOrEmpty(x)));
                        }
                    }
                    catch { /* TOTAL_CLIENTE_INFO não existe neste banco — ignora */ }
                }
                catch (Exception ex) { msg = ex.Message; }

                Invoke(() =>
                {
                    SetStatus(ok ? "✔" : "✘", msg,
                        ok ? Color.FromArgb(0, 140, 0) : Color.FromArgb(180, 0, 0),
                        clienteInfo);
                    btnTestar.Enabled = true;
                    ConexaoTestada?.Invoke(ok, msg, clienteInfo);
                });
            });
        }

        private string MontarConnectionString()
        {
            var porta    = int.TryParse(txtPorta.Text, out int p) ? p : 1433;
            var servidor = porta == 1433
                ? txtInstance.Text.Trim()
                : $"{txtInstance.Text.Trim()},{porta}";

            return $"Server={servidor};Database={txtDbName.Text.Trim()};" +
                   $"User Id={txtUsuario.Text.Trim()};Password={txtSenha.Text};" +
                   $"TrustServerCertificate=True;Connection Timeout=10;";
        }

        private void SetStatus(string icone, string msg, Color cor, string clienteInfo = "")
        {
            var temCliente = !string.IsNullOrEmpty(clienteInfo);

            painelStatus.Visible   = true;
            painelStatus.Height    = temCliente ? 60 : 42;
            painelStatus.BackColor = cor == Color.FromArgb(0, 140, 0)
                ? Color.FromArgb(232, 248, 232)
                : cor == Color.FromArgb(180, 0, 0)
                    ? Color.FromArgb(252, 232, 232)
                    : Color.FromArgb(245, 245, 245);

            lblStatusIcon.Text      = icone;
            lblStatusIcon.ForeColor = cor;
            lblStatusMsg.Text       = msg;
            lblStatusMsg.ForeColor  = cor;

            lblClienteInfo.Text    = clienteInfo;
            lblClienteInfo.Visible = temCliente;
        }

        // ── Helpers ──────────────────────────────────────────────────
        private static TextBox Campo(string valor) => new()
        {
            Text   = valor,
            Dock   = DockStyle.Fill,
            Margin = new Padding(0, 5, 0, 5),
            Height = 26,
            Font   = new Font("Segoe UI", 9.5f),
        };

        private static void AdicionarLinha(TableLayoutPanel t, int row, string label, Control ctrl)
        {
            t.Controls.Add(new Label
            {
                Text     = label,
                AutoSize = true,
                Anchor   = AnchorStyles.Left | AnchorStyles.Top,
                Padding  = new Padding(0, 9, 0, 0),
            }, 0, row);
            t.Controls.Add(ctrl, 1, row);
        }

        private static void Erro(string msg) =>
            MessageBox.Show(msg, "Conexão", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}