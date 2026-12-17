using Microsoft.Data.SqlClient;

namespace SqlBackupConfig
{
    /// <summary>
    /// Aba "⚙ App Config" — lê e grava diretamente na tabela TOTAL_CONFIG
    /// do banco de dados configurado:
    ///   enderecoBackup   → pasta onde o aplicativo armazena backups
    ///   qtdDiasApagarBkp → quantos dias manter os backups
    /// </summary>
    public class TabAppConfig : UserControl
    {
        private TextBox       txtEndereco  = new();
        private NumericUpDown numDias      = new();
        private Label         lblStatus    = new();
        private Button        btnCarregar  = new();
        private Button        btnSalvar    = new();
        private Button        btnBrowse    = new();
        private Button        btnCriar     = new();

        private BackupSection? _cfg;

        public TabAppConfig()
        {
            Dock = DockStyle.Fill;
            BuildLayout();
        }

        // ── Carregar / Salvar (chamado pelo FormConfig) ──────────────
        public void Carregar(BackupSection cfg)
        {
            _cfg = cfg;
            // Limpa status ao (re)carregar a aba
            MostrarStatus("", StatusTipo.Nenhum);
        }

        // ── Layout ───────────────────────────────────────────────────
        private void BuildLayout()
        {
            var scroll = new Panel
            {
                Dock       = DockStyle.Fill,
                AutoScroll = true,
                Padding    = new Padding(16, 12, 16, 12),
            };

            var layout = new TableLayoutPanel
            {
                ColumnCount  = 3,
                AutoSize     = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding      = new Padding(0),
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,  100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));

            // ── Título ───────────────────────────────────────────────
            var titulo = new Label
            {
                Text      = "Configurações do Aplicativo (TOTAL_CONFIG)",
                Font      = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 4),
            };
            layout.Controls.Add(titulo, 0, 0);
            layout.SetColumnSpan(titulo, 3);

            // ── Descrição ────────────────────────────────────────────
            var descricao = new Label
            {
                Text      = "Lê e grava diretamente na tabela TOTAL_CONFIG do banco de dados configurado.\n" +
                            "Use o botão abaixo para carregar os valores atuais antes de editar.",
                ForeColor = Color.Gray,
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 12),
            };
            layout.Controls.Add(descricao, 0, 1);
            layout.SetColumnSpan(descricao, 3);

            // ── Botão Carregar ───────────────────────────────────────
            btnCarregar = new Button
            {
                Text      = "🔄  Carregar do Banco",
                Height    = 32,
                BackColor = Color.FromArgb(0, 150, 136),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 0, 0, 14),
                AutoSize  = true,
            };
            btnCarregar.FlatAppearance.BorderSize = 0;
            btnCarregar.Click += BtnCarregar_Click;
            layout.Controls.Add(btnCarregar, 0, 2);
            layout.SetColumnSpan(btnCarregar, 3);

            // ── Separador ────────────────────────────────────────────
            var sep = Separador("Backup");
            layout.Controls.Add(sep, 0, 3);
            layout.SetColumnSpan(sep, 3);

            // ── Endereço de Backup ───────────────────────────────────
            txtEndereco = new TextBox
            {
                Dock   = DockStyle.Fill,
                Height = 26,
                Font   = new Font("Segoe UI", 9.5f),
                Margin = new Padding(0, 4, 4, 4),
                Enabled = false,
            };

            // Browse (…)
            btnBrowse = new Button
            {
                Text      = "…",
                Width     = 30,
                Height    = 26,
                BackColor = Color.FromArgb(220, 220, 220),
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 4, 2, 4),
                Enabled   = false,
            };
            btnBrowse.FlatAppearance.BorderSize = 0;
            btnBrowse.Click += async (_, _) =>
            {
                btnBrowse.Enabled = false;
                try
                {
                    var r = await PickFolderAsync(txtEndereco.Text, FindForm()?.Handle ?? IntPtr.Zero);
                    if (r != null) txtEndereco.Text = r;
                }
                finally { btnBrowse.Enabled = true; }
            };

            // Painel Browse + Criar lado a lado
            var painelBotoes = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize      = true,
                Margin        = new Padding(0, 4, 0, 4),
            };

            btnCriar = new Button
            {
                Text      = "📁 Criar",
                Height    = 26,
                AutoSize  = true,
                BackColor = Color.FromArgb(220, 220, 220),
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 0, 0, 0),
                Enabled   = false,
            };
            btnCriar.FlatAppearance.BorderSize = 0;
            btnCriar.Click += BtnCriar_Click;

            painelBotoes.Controls.Add(btnBrowse);
            painelBotoes.Controls.Add(btnCriar);

            layout.Controls.Add(Rotulo("Pasta de Backup:"), 0, 4);
            layout.Controls.Add(txtEndereco, 1, 4);
            layout.Controls.Add(painelBotoes, 2, 4);

            var dicaPasta = new Label
            {
                Text      = "Caminho onde o aplicativo armazena backups — precisa existir no servidor.\n" +
                            "Se a pasta não existir, use \"📁 Criar\" para criá-la agora.",
                ForeColor = Color.Gray,
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 10),
            };
            layout.Controls.Add(dicaPasta, 1, 5);
            layout.SetColumnSpan(dicaPasta, 2);

            // ── Quantidade de Dias ───────────────────────────────────
            numDias = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 9999,
                Value   = 30,
                Width   = 80,
                Margin  = new Padding(0, 4, 0, 4),
                Enabled = false,
            };

            var painelDias = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true };
            painelDias.Controls.Add(numDias);
            painelDias.Controls.Add(new Label
            {
                Text      = "dias  (0 = não apagar automaticamente)",
                AutoSize  = true,
                ForeColor = Color.Gray,
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                Margin    = new Padding(8, 8, 0, 0),
            });

            layout.Controls.Add(Rotulo("Manter backups:"), 0, 6);
            layout.Controls.Add(painelDias, 1, 6);
            layout.SetColumnSpan(painelDias, 2);

            // ── Botão Salvar ─────────────────────────────────────────
            layout.Controls.Add(new Label(), 0, 7); // espaçamento

            btnSalvar = new Button
            {
                Text      = "💾  Salvar no Banco",
                Height    = 34,
                AutoSize  = true,
                BackColor = Color.FromArgb(0, 120, 215),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 10, 0, 0),
                Enabled   = false,
            };
            btnSalvar.FlatAppearance.BorderSize = 0;
            btnSalvar.Click += BtnSalvar_Click;
            layout.Controls.Add(btnSalvar, 1, 7);
            layout.SetColumnSpan(btnSalvar, 2);

            // ── Painel de Status ─────────────────────────────────────
            lblStatus = new Label
            {
                AutoSize  = true,
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = Color.DimGray,
                Margin    = new Padding(0, 8, 0, 0),
                Visible   = false,
            };
            layout.Controls.Add(new Label(), 0, 8);
            layout.Controls.Add(lblStatus, 1, 8);
            layout.SetColumnSpan(lblStatus, 2);

            scroll.Controls.Add(layout);
            Controls.Add(scroll);
        }

        // ── Carregar do Banco ────────────────────────────────────────
        private void BtnCarregar_Click(object? s, EventArgs e)
        {
            if (_cfg == null) return;

            MostrarStatus("⏳ Conectando ao banco...", StatusTipo.Info);
            btnCarregar.Enabled = false;

            var connStr = MontarConnectionString(_cfg);

            Task.Run(() =>
            {
                try
                {
                    using var conn = new SqlConnection(connStr);
                    conn.Open();

                    using var cmd = new SqlCommand(
                        "SELECT enderecoBackup, qtdDiasApagarBkp FROM TOTAL_CONFIG", conn);
                    using var reader = cmd.ExecuteReader();

                    if (!reader.Read())
                    {
                        Invoke(() =>
                        {
                            MostrarStatus("⚠ Nenhum registro encontrado na tabela TOTAL_CONFIG.", StatusTipo.Aviso);
                            btnCarregar.Enabled = true;
                        });
                        return;
                    }

                    var endereco = reader["enderecoBackup"]?.ToString() ?? "";
                    var dias     = reader["qtdDiasApagarBkp"] is int d ? d
                                 : reader["qtdDiasApagarBkp"] is long l ? (int)l
                                 : int.TryParse(reader["qtdDiasApagarBkp"]?.ToString(), out int p) ? p : 0;

                    Invoke(() =>
                    {
                        txtEndereco.Text  = endereco;
                        numDias.Value     = Math.Clamp(dias, 0, 9999);

                        // Habilita campos e botões de edição
                        txtEndereco.Enabled = true;
                        btnBrowse.Enabled   = true;
                        btnCriar.Enabled    = true;
                        numDias.Enabled     = true;
                        btnSalvar.Enabled   = true;

                        MostrarStatus("✔ Configurações carregadas do banco.", StatusTipo.Ok);
                        btnCarregar.Enabled = true;
                    });
                }
                catch (Exception ex)
                {
                    Invoke(() =>
                    {
                        MostrarStatus($"✘ Erro: {ex.Message}", StatusTipo.Erro);
                        btnCarregar.Enabled = true;
                    });
                }
            });
        }

        // ── Salvar no Banco ──────────────────────────────────────────
        private void BtnSalvar_Click(object? s, EventArgs e)
        {
            if (_cfg == null) return;

            var endereco = txtEndereco.Text.Trim();
            var dias     = (int)numDias.Value;

            // Valida endereço
            if (string.IsNullOrWhiteSpace(endereco))
            {
                MostrarStatus("⚠ Informe o endereço de backup.", StatusTipo.Aviso);
                txtEndereco.Focus();
                return;
            }

            // Verifica se o caminho é sintaticamente válido
            if (!EhCaminhoValido(endereco))
            {
                MostrarStatus("⚠ O endereço digitado não é um caminho válido.", StatusTipo.Aviso);
                txtEndereco.Focus();
                return;
            }

            // Avisa se a pasta não existe (mas não bloqueia — o DBA pode querer salvar e criar depois)
            if (!Directory.Exists(endereco))
            {
                var dr = MessageBox.Show(
                    $"A pasta não existe:\n{endereco}\n\nDeseja criá-la agora?",
                    "Pasta não encontrada",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);

                if (dr == DialogResult.Cancel) return;
                if (dr == DialogResult.Yes)
                {
                    try { Directory.CreateDirectory(endereco); }
                    catch (Exception ex)
                    {
                        MostrarStatus($"✘ Não foi possível criar a pasta: {ex.Message}", StatusTipo.Erro);
                        return;
                    }
                    MostrarStatus("📁 Pasta criada com sucesso.", StatusTipo.Ok);
                }
                // Se "Não": salva mesmo assim (pasta pode ser em servidor remoto)
            }

            MostrarStatus("⏳ Salvando no banco...", StatusTipo.Info);
            btnSalvar.Enabled = false;

            var connStr = MontarConnectionString(_cfg);

            Task.Run(() =>
            {
                try
                {
                    using var conn = new SqlConnection(connStr);
                    conn.Open();

                    using var cmd = new SqlCommand(
                        "UPDATE TOTAL_CONFIG SET enderecoBackup = @end, qtdDiasApagarBkp = @dias", conn);
                    cmd.Parameters.AddWithValue("@end",  endereco);
                    cmd.Parameters.AddWithValue("@dias", dias);

                    var linhas = cmd.ExecuteNonQuery();

                    Invoke(() =>
                    {
                        if (linhas == 0)
                            MostrarStatus("⚠ Nenhuma linha atualizada — verifique se TOTAL_CONFIG tem registros.", StatusTipo.Aviso);
                        else
                            MostrarStatus($"✔ Salvo com sucesso! ({linhas} linha(s) atualizada(s))", StatusTipo.Ok);

                        btnSalvar.Enabled = true;
                    });
                }
                catch (Exception ex)
                {
                    Invoke(() =>
                    {
                        MostrarStatus($"✘ Erro ao salvar: {ex.Message}", StatusTipo.Erro);
                        btnSalvar.Enabled = true;
                    });
                }
            });
        }

        // ── Criar pasta ──────────────────────────────────────────────
        private void BtnCriar_Click(object? s, EventArgs e)
        {
            var endereco = txtEndereco.Text.Trim();
            if (string.IsNullOrWhiteSpace(endereco))
            {
                MostrarStatus("⚠ Informe o endereço antes de criar a pasta.", StatusTipo.Aviso);
                return;
            }
            if (!EhCaminhoValido(endereco))
            {
                MostrarStatus("⚠ O endereço não é um caminho válido.", StatusTipo.Aviso);
                return;
            }
            if (Directory.Exists(endereco))
            {
                MostrarStatus("ℹ A pasta já existe.", StatusTipo.Info);
                return;
            }
            try
            {
                Directory.CreateDirectory(endereco);
                MostrarStatus($"📁 Pasta criada: {endereco}", StatusTipo.Ok);
            }
            catch (Exception ex)
            {
                MostrarStatus($"✘ Não foi possível criar: {ex.Message}", StatusTipo.Erro);
            }
        }

        // ── Helpers ──────────────────────────────────────────────────
        private static string MontarConnectionString(BackupSection cfg)
        {
            var servidor = cfg.Porta == 1433
                ? cfg.Instance
                : $"{cfg.Instance},{cfg.Porta}";

            return $"Server={servidor};Database={cfg.DbName};" +
                   $"User Id={cfg.Usuario};Password={cfg.Senha};" +
                   $"TrustServerCertificate=True;Connection Timeout=10;";
        }

        private static bool EhCaminhoValido(string caminho)
        {
            try
            {
                // Path.GetFullPath lança exceção para caminhos inválidos
                var _ = Path.GetFullPath(caminho);
                return Path.IsPathRooted(caminho); // precisa ser absoluto
            }
            catch { return false; }
        }

        private static Label Rotulo(string texto) => new()
        {
            Text     = texto,
            AutoSize = true,
            Anchor   = AnchorStyles.Left | AnchorStyles.Top,
            Padding  = new Padding(0, 8, 0, 0),
        };

        private static Panel Separador(string titulo)
        {
            var p = new Panel { Width = 520, Height = 28, Margin = new Padding(0, 8, 0, 4) };
            p.Controls.Add(new Label
            {
                Text      = titulo,
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Location  = new Point(0, 4),
            });
            p.Controls.Add(new Panel
            {
                Location  = new Point(0, 26),
                Width     = 520,
                Height    = 1,
                BackColor = Color.FromArgb(210, 210, 210),
            });
            return p;
        }

        private enum StatusTipo { Nenhum, Ok, Aviso, Erro, Info }

        private void MostrarStatus(string texto, StatusTipo tipo)
        {
            if (string.IsNullOrEmpty(texto)) { lblStatus.Visible = false; return; }

            lblStatus.Text = texto;
            lblStatus.ForeColor = tipo switch
            {
                StatusTipo.Ok    => Color.FromArgb(0, 140, 0),
                StatusTipo.Aviso => Color.FromArgb(180, 100, 0),
                StatusTipo.Erro  => Color.FromArgb(180, 0, 0),
                _                => Color.DimGray,
            };
            lblStatus.Visible = true;
        }

        private static Task<string?> PickFolderAsync(string initialPath, IntPtr ownerHandle)
        {
            var tcs = new TaskCompletionSource<string?>();
            var t = new Thread(() =>
            {
                try
                {
                    using var dlg = new FolderBrowserDialog
                    {
                        Description         = "Selecione a pasta de backup do aplicativo",
                        ShowNewFolderButton = true,
                        SelectedPath        = System.IO.Directory.Exists(initialPath) ? initialPath : "",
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
}
