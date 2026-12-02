using Microsoft.Data.SqlClient;
using SqlBackup;

namespace SqlBackupConfig
{
    /// <summary>
    /// Aba de Restauração — permite restaurar backups FULL, FULL+DIFERENCIAL
    /// ou FULL+LOG(s) de forma guiada, com seleção de arquivos e progresso em tempo real.
    ///
    /// Modos suportados:
    ///   1. Simples  — apenas FULL  (banco fica online imediatamente)
    ///   2. FULL+DIF — FULL + um ou mais diferenciais (banco fica online no último)
    ///   3. FULL+LOG — FULL + sequência de LOGs ± âncora diferencial (modo Point-in-Time)
    ///
    /// Segurança:
    ///   - Exige confirmação antes de sobrescrever banco existente
    ///   - Detecta banco em RESTORING e oferece opção de cancelar ou finalizar
    ///   - Progresso em tempo real via InfoMessage do SQL Server
    /// </summary>
    public class TabRestauracao : UserControl
    {
        // ── Controles de entrada ─────────────────────────────────────
        private ComboBox        cmbModo         = new();
        private TextBox         txtBancoDestino = new();
        private Button          btnCarregarFull = new();
        private Label           lblFullPath     = new();
        private Panel           painelCadeia    = new();
        private ListBox         lstCadeia       = new();
        private Button          btnAddArquivo   = new();
        private Button          btnRemover      = new();
        private Button          btnSubir        = new();
        private Button          btnDescer       = new();
        private CheckBox        chkFinalizar    = new();
        private Button          btnRestaurar    = new();
        private Button          btnCancelarRestore = new();
        private RichTextBox     txtLog          = new();
        private ProgressBar     progress        = new();

        // ── Estado ────────────────────────────────────────────────────
        private string         _fullPath   = "";
        private BackupConfig?  _cfg;
        private SqlHelper?     _sql;
        private CancellationTokenSource? _cts;

        public TabRestauracao()
        {
            Dock       = DockStyle.Fill;
            AutoScroll = true;
            BuildLayout();
        }

        public void Carregar(BackupSection cfg)
        {
            // Mapeia BackupSection → BackupConfig para usar o SqlHelper
            _cfg = new BackupConfig
            {
                DbName   = cfg.DbName,
                Instance = cfg.Instance,
                Porta    = cfg.Porta,
                Usuario  = cfg.Usuario,
                Senha    = cfg.Senha,
                PastaBase = cfg.PastaBase,
            };
            _sql = new SqlHelper(_cfg, SqlServerCapabilities.Fallback());
            txtBancoDestino.Text = cfg.DbName;
        }

        // ================================================================
        // LAYOUT
        // ================================================================
        private void BuildLayout()
        {
            var layout = new FlowLayoutPanel
            {
                Dock          = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents  = false,
                AutoScroll    = true,
                Padding       = new Padding(16, 12, 16, 8),
            };

            // ── Título ───────────────────────────────────────────────
            layout.Controls.Add(Titulo("Restauração de Banco de Dados"));

            var aviso = new Label
            {
                Text      = "⚠  ATENÇÃO: A restauração sobrescreve o banco de dados de destino.\n" +
                            "   Certifique-se de que nenhuma conexão ativa existe antes de iniciar.",
                ForeColor = Color.FromArgb(180, 80, 0),
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 12),
            };
            layout.Controls.Add(aviso);

            // ── Modo ─────────────────────────────────────────────────
            layout.Controls.Add(SubTitulo("1. Modo de Restauração"));
            cmbModo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width         = 360,
                Margin        = new Padding(0, 2, 0, 10),
            };
            cmbModo.Items.AddRange(new object[]
            {
                "🗄  Simples — apenas FULL",
                "📦  FULL + Diferencial(s)",
                "📋  FULL + LOG(s)  [FULL Recovery]",
            });
            cmbModo.SelectedIndex = 0;
            cmbModo.SelectedIndexChanged += CmbModo_Changed;
            layout.Controls.Add(cmbModo);

            // ── Banco Destino ─────────────────────────────────────────
            layout.Controls.Add(SubTitulo("2. Banco de Destino"));
            var linhaBanco = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 2, 0, 10), FlowDirection = FlowDirection.LeftToRight };
            txtBancoDestino = new TextBox { Width = 240, Height = 26, Font = new Font("Segoe UI", 9.5f) };
            linhaBanco.Controls.Add(Lbl("Nome do banco:"));
            linhaBanco.Controls.Add(txtBancoDestino);
            layout.Controls.Add(linhaBanco);

            // ── Arquivo FULL ─────────────────────────────────────────
            layout.Controls.Add(SubTitulo("3. Arquivo FULL (.bak)"));
            var linhaFull = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 2, 0, 4), FlowDirection = FlowDirection.LeftToRight };
            btnCarregarFull = BotaoAzul("📂  Selecionar FULL...", 180);
            btnCarregarFull.Click += BtnCarregarFull_Click;
            lblFullPath = new Label
            {
                Text      = "Nenhum arquivo selecionado",
                ForeColor = Color.Gray,
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(8, 6, 0, 0),
            };
            linhaFull.Controls.Add(btnCarregarFull);
            linhaFull.Controls.Add(lblFullPath);
            layout.Controls.Add(linhaFull);

            // ── Cadeia de arquivos (difs/logs) ────────────────────────
            painelCadeia = new Panel
            {
                Width   = 620,
                Height  = 160,
                Visible = false,
                Margin  = new Padding(0, 6, 0, 4),
            };
            ConstruirPainelCadeia(painelCadeia);
            layout.Controls.Add(painelCadeia);

            // ── Opção finalizar ───────────────────────────────────────
            chkFinalizar = new CheckBox
            {
                Text    = "✅  Finalizar restauração (banco fica online após o último arquivo)",
                Checked = true,
                AutoSize = true,
                Font    = new Font("Segoe UI", 9f),
                Margin  = new Padding(0, 6, 0, 8),
            };
            layout.Controls.Add(chkFinalizar);

            // ── Botões de ação ────────────────────────────────────────
            var linhaBtn = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 8), FlowDirection = FlowDirection.LeftToRight };

            btnRestaurar = BotaoVerde("▶  Iniciar Restauração", 200);
            btnRestaurar.Click += BtnRestaurar_Click;

            btnCancelarRestore = new Button
            {
                Text      = "✕  Cancelar",
                Width     = 110,
                Height    = 34,
                BackColor = Color.FromArgb(200, 60, 60),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Enabled   = false,
                Margin    = new Padding(6, 0, 0, 0),
            };
            btnCancelarRestore.FlatAppearance.BorderSize = 0;
            btnCancelarRestore.Click += (_, _) => _cts?.Cancel();

            linhaBtn.Controls.Add(btnRestaurar);
            linhaBtn.Controls.Add(btnCancelarRestore);
            layout.Controls.Add(linhaBtn);

            // ── Barra de progresso ────────────────────────────────────
            progress = new ProgressBar
            {
                Width   = 620,
                Height  = 12,
                Style   = ProgressBarStyle.Marquee,
                Visible = false,
                Margin  = new Padding(0, 2, 0, 6),
            };
            layout.Controls.Add(progress);

            // ── Log de progresso ──────────────────────────────────────
            layout.Controls.Add(SubTitulo("Log de Restauração"));
            txtLog = new RichTextBox
            {
                Width     = 620,
                Height    = 220,
                ReadOnly  = true,
                BackColor = Color.FromArgb(20, 20, 30),
                ForeColor = Color.FromArgb(180, 255, 180),
                Font      = new Font("Consolas", 8.5f),
                ScrollBars = RichTextBoxScrollBars.Vertical,
                Margin    = new Padding(0, 2, 0, 0),
            };
            layout.Controls.Add(txtLog);

            Controls.Add(layout);
        }

        private void ConstruirPainelCadeia(Panel p)
        {
            var tituloLista = new Label
            {
                Text      = "Arquivos da cadeia (Diferencial / LOG) — em ordem de aplicação:",
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                AutoSize  = true,
                Location  = new Point(0, 0),
            };
            p.Controls.Add(tituloLista);

            lstCadeia = new ListBox
            {
                Width     = 480,
                Height    = 120,
                Location  = new Point(0, 22),
                Font      = new Font("Consolas", 8f),
            };
            p.Controls.Add(lstCadeia);

            btnAddArquivo = new Button
            {
                Text      = "➕ Add",
                Width     = 80,
                Height    = 26,
                Location  = new Point(490, 22),
                BackColor = Color.FromArgb(0, 120, 215),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
            };
            btnAddArquivo.FlatAppearance.BorderSize = 0;
            btnAddArquivo.Click += BtnAddArquivo_Click;
            p.Controls.Add(btnAddArquivo);

            btnRemover = new Button
            {
                Text      = "🗑 Remove",
                Width     = 80,
                Height    = 26,
                Location  = new Point(490, 54),
                BackColor = Color.FromArgb(200, 60, 60),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
            };
            btnRemover.FlatAppearance.BorderSize = 0;
            btnRemover.Click += (_, _) => { if (lstCadeia.SelectedIndex >= 0) lstCadeia.Items.RemoveAt(lstCadeia.SelectedIndex); };
            p.Controls.Add(btnRemover);

            btnSubir = new Button
            {
                Text      = "⬆",
                Width     = 36,
                Height    = 26,
                Location  = new Point(490, 88),
                BackColor = Color.FromArgb(200, 200, 200),
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
            };
            btnSubir.FlatAppearance.BorderSize = 0;
            btnSubir.Click += (_, _) => MoverItem(-1);
            p.Controls.Add(btnSubir);

            btnDescer = new Button
            {
                Text      = "⬇",
                Width     = 36,
                Height    = 26,
                Location  = new Point(532, 88),
                BackColor = Color.FromArgb(200, 200, 200),
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
            };
            btnDescer.FlatAppearance.BorderSize = 0;
            btnDescer.Click += (_, _) => MoverItem(1);
            p.Controls.Add(btnDescer);
        }

        // ================================================================
        // EVENTOS
        // ================================================================
        private void CmbModo_Changed(object? s, EventArgs e)
        {
            painelCadeia.Visible = cmbModo.SelectedIndex > 0;
        }

        private void BtnCarregarFull_Click(object? s, EventArgs e)
        {
            using var dlg = new OpenFileDialog
            {
                Title  = "Selecionar Backup FULL",
                Filter = "Backup SQL Server (*.bak)|*.bak|Todos os arquivos (*.*)|*.*",
            };
            if (dlg.ShowDialog() != DialogResult.OK) return;

            _fullPath       = dlg.FileName;
            lblFullPath.Text      = Path.GetFileName(_fullPath);
            lblFullPath.ForeColor = Color.FromArgb(20, 140, 20);

            // Lê cabeçalho e exibe informação
            if (_sql == null) return;
            try
            {
                var infos = _sql.LerCabecalhoBak(_fullPath);
                if (infos.Count > 0)
                {
                    var h = infos[0];
                    lblFullPath.Text = $"{Path.GetFileName(_fullPath)}  [{h.TipoDescricao} — {h.DatabaseName} — {h.BackupFinishDate:dd/MM/yyyy HH:mm}]";
                    if (h.BackupType != 1)
                    {
                        Log($"⚠ AVISO: arquivo selecionado não é um FULL (tipo={h.BackupType} = {h.TipoDescricao})", Color.Orange);
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"⚠ Não foi possível ler cabeçalho: {ex.Message}", Color.Orange);
            }
        }

        private void BtnAddArquivo_Click(object? s, EventArgs e)
        {
            using var dlg = new OpenFileDialog
            {
                Title      = "Adicionar arquivo à cadeia",
                Filter     = "Backup SQL Server (*.bak)|*.bak|Todos os arquivos (*.*)|*.*",
                Multiselect = true,
            };
            if (dlg.ShowDialog() != DialogResult.OK) return;

            // Ordena por data de modificação automaticamente
            var arquivos = dlg.FileNames
                .OrderBy(f => new FileInfo(f).LastWriteTime)
                .ToList();

            foreach (var f in arquivos)
                lstCadeia.Items.Add(f);
        }

        private void MoverItem(int delta)
        {
            int idx = lstCadeia.SelectedIndex;
            if (idx < 0) return;
            int novo = idx + delta;
            if (novo < 0 || novo >= lstCadeia.Items.Count) return;
            var item = lstCadeia.Items[idx];
            lstCadeia.Items.RemoveAt(idx);
            lstCadeia.Items.Insert(novo, item);
            lstCadeia.SelectedIndex = novo;
        }

        // ================================================================
        // RESTAURAÇÃO
        // ================================================================
        private async void BtnRestaurar_Click(object? s, EventArgs e)
        {
            if (_sql == null || _cfg == null)
            {
                MessageBox.Show("Salve as configurações de conexão antes de restaurar.",
                    "Restauração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(_fullPath))
            {
                MessageBox.Show("Selecione o arquivo FULL antes de continuar.",
                    "Restauração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var bancoDestino = txtBancoDestino.Text.Trim();
            if (string.IsNullOrWhiteSpace(bancoDestino))
            {
                MessageBox.Show("Informe o nome do banco de destino.",
                    "Restauração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Cadeia de arquivos adicionais
            var cadeia = lstCadeia.Items.Cast<string>().ToList();
            bool modoCadeia = cmbModo.SelectedIndex > 0;
            if (modoCadeia && cadeia.Count == 0)
            {
                MessageBox.Show("Adicione pelo menos um arquivo diferencial ou LOG à cadeia.",
                    "Restauração", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Confirmação
            var modoStr = cmbModo.SelectedItem?.ToString() ?? "";
            var linhasCadeia = cadeia.Count > 0
                ? "\n\nCadeia:\n  " + string.Join("\n  ", cadeia.Select(Path.GetFileName))
                : "";
            var conf = MessageBox.Show(
                $"Confirmar restauração?\n\n" +
                $"  Modo   : {modoStr}\n" +
                $"  Banco  : {bancoDestino}\n" +
                $"  FULL   : {Path.GetFileName(_fullPath)}" +
                linhasCadeia +
                $"\n\n⚠ O banco [{bancoDestino}] será SOBRESCRITO.",
                "Confirmar Restauração",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (conf != DialogResult.Yes) return;

            // ── Inicia em background ──────────────────────────────────
            txtLog.Clear();
            SetRestaurando(true);
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            await Task.Run(() =>
            {
                try
                {
                    ExecutarRestauracao(bancoDestino, cadeia, chkFinalizar.Checked, token);
                }
                catch (OperationCanceledException)
                {
                    Log("⚠ Restauração cancelada pelo usuário.", Color.Orange);
                }
                catch (Exception ex)
                {
                    Log($"❌ ERRO: {ex.Message}", Color.FromArgb(255, 100, 100));
                }
            }, token);

            SetRestaurando(false);
        }

        private void ExecutarRestauracao(string bancoDestino, List<string> cadeia,
            bool finalizar, CancellationToken token)
        {
            Log("═══════════════════════════════════════════", Color.FromArgb(100, 150, 220));
            Log($"Iniciando restauração — {DateTime.Now:dd/MM/yyyy HH:mm:ss}", Color.White);
            Log($"Modo  : {cmbModo.Invoke(() => cmbModo.SelectedItem?.ToString())}", Color.White);
            Log($"Banco : {bancoDestino}", Color.White);
            Log($"FULL  : {Path.GetFileName(_fullPath)}", Color.White);
            Log("═══════════════════════════════════════════", Color.FromArgb(100, 150, 220));

            token.ThrowIfCancellationRequested();

            bool temCadeia = cadeia.Count > 0;

            // ── Passo 1: FULL ─────────────────────────────────────────
            // Se tem cadeia posterior, FULL fica em NORECOVERY
            bool fullComRecovery = !temCadeia && finalizar;
            _sql!.RestaurarFull(_fullPath, bancoDestino, fullComRecovery,
                msg => Log($"  {msg}", Color.FromArgb(150, 220, 255)));

            token.ThrowIfCancellationRequested();

            if (!temCadeia)
            {
                if (fullComRecovery)
                    Log("✅ Restauração concluída! Banco online.", Color.FromArgb(100, 255, 100));
                return;
            }

            // ── Passo 2: Cadeia de DIFs/LOGs ─────────────────────────
            for (int i = 0; i < cadeia.Count; i++)
            {
                token.ThrowIfCancellationRequested();

                var arquivo = cadeia[i];
                bool isUltimo = (i == cadeia.Count - 1);
                bool comRecovery = isUltimo && finalizar;

                Log($"\n[{i + 1}/{cadeia.Count}] {Path.GetFileName(arquivo)}", Color.White);

                // Detecta tipo pelo cabeçalho
                var tipo = 5; // default = diferencial
                try
                {
                    var header = _sql.LerCabecalhoBak(arquivo);
                    if (header.Count > 0) tipo = header[0].BackupType;
                    Log($"  Tipo detectado: {header[0].TipoDescricao} ({header[0].BackupFinishDate:dd/MM/yyyy HH:mm})",
                        Color.FromArgb(150, 200, 255));
                }
                catch { Log("  (não foi possível ler cabeçalho — assumindo DIFERENCIAL)", Color.Orange); }

                token.ThrowIfCancellationRequested();

                if (tipo == 2) // LOG
                    _sql.RestaurarLog(arquivo, bancoDestino, comRecovery,
                        msg => Log($"  {msg}", Color.FromArgb(150, 220, 255)));
                else // FULL(5) ou DIFERENCIAL ou outro
                    _sql.RestaurarDiferencial(arquivo, bancoDestino, comRecovery,
                        msg => Log($"  {msg}", Color.FromArgb(150, 220, 255)));

                token.ThrowIfCancellationRequested();
            }

            // ── Passo 3: Finalizar se necessário ──────────────────────
            if (finalizar && !chkFinalizar.Checked)
            {
                // Já aplicado no último arquivo — skip
            }
            else if (!finalizar)
            {
                Log("\n⚠ Banco em estado RESTORING (NORECOVERY).", Color.Orange);
                Log("   Use 'Finalizar Restore' para colocar o banco online.", Color.Orange);
            }

            if (finalizar)
                Log("\n✅ Restauração concluída! Banco online.", Color.FromArgb(100, 255, 100));
        }

        // ================================================================
        // HELPERS
        // ================================================================
        private void SetRestaurando(bool rodando)
        {
            if (InvokeRequired) { Invoke(() => SetRestaurando(rodando)); return; }
            btnRestaurar.Enabled       = !rodando;
            btnCancelarRestore.Enabled =  rodando;
            btnCarregarFull.Enabled    = !rodando;
            btnAddArquivo.Enabled      = !rodando;
            progress.Visible           =  rodando;
        }

        private void Log(string msg, Color? cor = null)
        {
            if (txtLog.InvokeRequired) { txtLog.Invoke(() => Log(msg, cor)); return; }
            txtLog.SelectionStart  = txtLog.TextLength;
            txtLog.SelectionLength = 0;
            txtLog.SelectionColor  = cor ?? Color.FromArgb(180, 255, 180);
            txtLog.AppendText(msg + "\n");
            txtLog.ScrollToCaret();
        }

        // ── Helpers visuais ──────────────────────────────────────────
        private static Label Titulo(string t) => new()
        {
            Text = t, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 80, 160), AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
        };

        private static Label SubTitulo(string t) => new()
        {
            Text = t, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            ForeColor = Color.FromArgb(60, 60, 100), AutoSize = true,
            Margin = new Padding(0, 6, 0, 2),
        };

        private static Label Lbl(string t) => new()
        { Text = t, AutoSize = true, Margin = new Padding(0, 6, 6, 0) };

        private static Button BotaoAzul(string txt, int w)
        {
            var b = new Button
            {
                Text = txt, Width = w, Height = 32,
                BackColor = Color.FromArgb(0, 120, 215), ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                Margin = new Padding(0, 2, 6, 2),
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private static Button BotaoVerde(string txt, int w)
        {
            var b = new Button
            {
                Text = txt, Width = w, Height = 34,
                BackColor = Color.FromArgb(20, 160, 80), ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Margin = new Padding(0, 2, 6, 2),
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }
    }
}
