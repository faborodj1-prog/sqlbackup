namespace SqlBackupConfig
{
    public class TabPastas : UserControl
    {
        private TextBox       txtPastaBase       = new();
        private NumericUpDown numMaxDiasZip      = new();
        private NumericUpDown numMaxQuebrasZip   = new();
        private NumericUpDown numMaxDiasRecente  = new();
        private NumericUpDown numMaxDiasBusca    = new();
        private NumericUpDown numMaxCopias       = new();

        private static readonly ToolTip _tip = new()
        {
            AutoPopDelay = 10000,
            InitialDelay = 300,
            ReshowDelay  = 200,
        };

        public TabPastas()
        {
            Dock    = DockStyle.Fill;
            Padding = new Padding(16, 12, 16, 12);
            BuildLayout();
        }

        private void BuildLayout()
        {
            var layout = new TableLayoutPanel
            {
                Dock        = DockStyle.Top,
                ColumnCount = 3,
                AutoSize    = true,
                Padding     = new Padding(0),
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));

            // ── Título ───────────────────────────────────────────────
            var titulo = new Label
            {
                Text      = "Pastas de Backup",
                Font      = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 16),
            };
            layout.Controls.Add(titulo, 0, 0);
            layout.SetColumnSpan(titulo, 3);

            // ── Pasta Base ───────────────────────────────────────────
            txtPastaBase = new TextBox
            {
                Text   = @"C:\Infototal\Backup",
                Dock   = DockStyle.Fill,
                Height = 26,
                Font   = new Font("Segoe UI", 9.5f),
                Margin = new Padding(0, 4, 4, 4),
            };

            var btnBrowse = new Button
            {
                Text      = "…",
                Width     = 36,
                Height    = 26,
                BackColor = Color.FromArgb(220, 220, 220),
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 4, 0, 4),
            };
            btnBrowse.FlatAppearance.BorderSize = 0;
            btnBrowse.Click += async (_, _) =>
            {
                btnBrowse.Enabled = false;
                try
                {
                    var r = await PickFolderAsync(txtPastaBase.Text, FindForm()?.Handle ?? IntPtr.Zero);
                    if (r != null) txtPastaBase.Text = r;
                }
                finally { btnBrowse.Enabled = true; }
            };

            layout.Controls.Add(RotuloLinha("Pasta Base:", "Raiz onde todos os arquivos de backup serão gravados.\n" +
                "Subpastas criadas automaticamente:\n" +
                "  ciclo_DDMMYYYY\\  → arquivos ativos do ciclo\n" +
                "  zip\\             → ciclos normais compactados\n" +
                "  zip\\quebras\\     → ciclos com quebra de rotina\n" +
                "  backup_salvo\\    → cópias de segurança\n" +
                "  logs\\            → histórico de execuções"), 0, 1);
            layout.Controls.Add(txtPastaBase, 1, 1);
            layout.Controls.Add(btnBrowse,    2, 1);

            // ── Separador Retenção ───────────────────────────────────
            var sepRetencao = Separador("Retenção");
            layout.Controls.Add(sepRetencao, 0, 2);
            layout.SetColumnSpan(sepRetencao, 3);

            // ── Numéricos de retenção ────────────────────────────────
            numMaxDiasZip    = Numerico(5);
            numMaxQuebrasZip = Numerico(5);
            numMaxDiasRecente  = Numerico(7);
            numMaxDiasBusca  = Numerico(10);
            numMaxCopias     = Numerico(2);
            numMaxCopias.Name = "MaxCopias";

            AdicionarNumerico(layout, 3, "Ciclos normais (zip\\):",
                numMaxDiasZip,
                "Quantidade de ZIPs de ciclos normais a manter na pasta zip\\.\n\n" +
                "Cada ZIP representa um ciclo completo (FULL + incrementais).\n" +
                "ZIPs mais antigos que esse limite são removidos automaticamente.\n\n" +
                "Exemplo: 5 ciclos com FULL semanal = ~35 dias de cobertura.\n" +
                "ZIPs de quebra de ciclo NÃO contam neste limite.");

            AdicionarNumerico(layout, 4, "Ciclos com quebra (zip\\quebras\\):",
                numMaxQuebrasZip,
                "Quantidade de ZIPs de quebra de ciclo a manter na pasta zip\\quebras\\.\n\n" +
                "Uma quebra ocorre quando o SQL Server detecta um FULL externo\n" +
                "(feito manualmente via SSMS ou outro sistema). O ciclo atual é\n" +
                "compactado e salvo aqui antes de reiniciar com o novo FULL como base.\n\n" +
                "Esses ZIPs são separados dos ciclos normais para não disputar\n" +
                "os slots de retenção com os backups regulares.");

            AdicionarNumerico(layout, 5, "Dias recentes (msdb):",
                numMaxDiasRecente,
                "Backups registrados no msdb mais antigos que este número de dias\n" +
                "são ignorados nas comparações do motor.\n\n" +
                "Evita que backups históricos muito antigos interfiram na detecção\n" +
                "de quebra de ciclo ou na escolha de estratégia.");

            AdicionarNumerico(layout, 6, "Dias de busca (corrupção):",
                numMaxDiasBusca,
                "Quantos ciclos anteriores o motor deve procurar em caso de\n" +
                "corrupção ou ciclo vazio sem FULL local.\n\n" +
                "Se existir um FULL no msdb dentro desse intervalo, o motor gera\n" +
                "um diferencial transitório em vez de um novo FULL completo.");

            AdicionarNumerico(layout, 7, "Cópias salvas (corrupção):",
                numMaxCopias,
                "Quantos ZIPs são copiados para a pasta backup_salvo\\ quando\n" +
                "o motor detecta corrupção ou quebra de cadeia LSN.\n\n" +
                "Essas cópias servem como seguro extra antes de reiniciar o ciclo.");

            Controls.Add(layout);
        }

        // ── Carregar / Salvar ────────────────────────────────────────
        public void Carregar(BackupSection cfg)
        {
            txtPastaBase.Text        = cfg.PastaBase;
            numMaxDiasZip.Value      = Math.Clamp(cfg.MaxDiasZip,      1, 365);
            numMaxQuebrasZip.Value   = Math.Clamp(cfg.MaxQuebrasZip,   1, 365);
            numMaxDiasRecente.Value  = Math.Clamp(cfg.MaxDiasRecente,  1, 365);
            numMaxDiasBusca.Value    = Math.Clamp(cfg.MaxDiasBusca,    1, 365);
            numMaxCopias.Value       = Math.Clamp(cfg.MaxCopias,       1, 20);
        }

        public void Salvar(BackupSection cfg)
        {
            cfg.PastaBase      = txtPastaBase.Text.Trim();
            cfg.MaxDiasZip     = (int)numMaxDiasZip.Value;
            cfg.MaxQuebrasZip  = (int)numMaxQuebrasZip.Value;
            cfg.MaxDiasRecente = (int)numMaxDiasRecente.Value;
            cfg.MaxDiasBusca   = (int)numMaxDiasBusca.Value;
            cfg.MaxCopias      = (int)numMaxCopias.Value;
        }

        public bool Validar()
        {
            if (string.IsNullOrWhiteSpace(txtPastaBase.Text))
            {
                MessageBox.Show("Informe a pasta base de backup.",
                    "Pastas", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        // ── Helpers ──────────────────────────────────────────────────
        private static Label RotuloLinha(string texto, string tooltip)
        {
            var lbl = new Label
            {
                Text     = texto,
                AutoSize = true,
                Anchor   = AnchorStyles.Left | AnchorStyles.Top,
                Padding  = new Padding(0, 8, 0, 0),
            };
            if (!string.IsNullOrEmpty(tooltip))
                _tip.SetToolTip(lbl, tooltip);
            return lbl;
        }

        private static Panel Separador(string titulo)
        {
            var p = new Panel { Width = 520, Height = 28, Margin = new Padding(0, 12, 0, 4) };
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

        private static NumericUpDown Numerico(int valor) => new()
        {
            Minimum = 1,
            Maximum = 365,
            Value   = valor,
            Width   = 70,
            Margin  = new Padding(0, 4, 0, 4),
        };

        private static void AdicionarNumerico(TableLayoutPanel t, int row, string label,
            NumericUpDown num, string tooltip)
        {
            // Rótulo com ℹ que mostra tooltip
            var paineLabel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize      = true,
                Anchor        = AnchorStyles.Left | AnchorStyles.Top,
                Padding       = new Padding(0, 4, 0, 0),
            };
            paineLabel.Controls.Add(new Label
            {
                Text     = label,
                AutoSize = true,
                Padding  = new Padding(0, 4, 4, 0),
            });

            var info = new Label
            {
                Text      = "ℹ",
                AutoSize  = true,
                ForeColor = Color.FromArgb(30, 100, 200),
                Font      = new Font("Segoe UI", 9.5f),
                Cursor    = Cursors.Help,
                Padding   = new Padding(0, 2, 0, 0),
            };
            _tip.SetToolTip(info, tooltip);
            paineLabel.Controls.Add(info);
            t.Controls.Add(paineLabel, 0, row);

            var painel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize      = true,
            };
            painel.Controls.Add(num);
            t.Controls.Add(painel, 1, row);
            t.SetColumnSpan(painel, 2);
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
                        Description         = "Selecione a pasta base de backup",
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
