namespace SqlBackupConfig
{
    public class TabPastas : UserControl
    {
        private TextBox       txtPastaBase    = new();
        private NumericUpDown numMaxDiasZip      = new();
        private NumericUpDown numMaxDiasRecente  = new();
        private NumericUpDown numMaxDiasBusca = new();
        private NumericUpDown numMaxCopias    = new();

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
            btnBrowse.Click += (_, _) =>
            {
                using var dlg = new FolderBrowserDialog
                {
                    Description  = "Selecione a pasta base de backup",
                    SelectedPath = txtPastaBase.Text,
                };
                if (dlg.ShowDialog() == DialogResult.OK)
                    txtPastaBase.Text = dlg.SelectedPath;
            };

            layout.Controls.Add(RotuloLinha("Pasta Base:"), 0, 1);
            layout.Controls.Add(txtPastaBase, 1, 1);
            layout.Controls.Add(btnBrowse,    2, 1);

            // ── Dica de subpastas ────────────────────────────────────
            var dica = new Label
            {
                Text      = "ℹ  Subpastas zip\\ e backup_salvo\\ são criadas automaticamente dentro da pasta base.\n" +
                            "    Os ciclos ficam em pastas ciclo_DDMMYYYY\\ enquanto estão ativos.",
                ForeColor = Color.Gray,
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 16),
            };
            layout.Controls.Add(dica, 0, 2);
            layout.SetColumnSpan(dica, 3);

            // ── Separador Retenção ───────────────────────────────────
            var sepRetencao = Separador("Retenção");
            layout.Controls.Add(sepRetencao, 0, 3);
            layout.SetColumnSpan(sepRetencao, 3);

            // ── Numéricos de retenção ────────────────────────────────
            numMaxDiasZip      = Numerico(5,  "Quantidade de ciclos de backup (ZIPs) a manter");
            numMaxDiasRecente  = Numerico(7,  "Backups do msdb mais antigos que isso são ignorados");
            numMaxDiasBusca = Numerico(10, "Quantos dias atrás buscar ZIPs em caso de corrupção");
            numMaxCopias    = Numerico(2,  "Quantos ZIPs copiar para pasta de segurança");
            numMaxCopias.Name = "MaxCopias";

            AdicionarNumerico(layout, 4, "Ciclos (ZIPs) a guardar:",    numMaxDiasZip,   "Mantém os N ciclos mais recentes. ZIPs além desse limite são apagados.");
            AdicionarNumerico(layout, 5, "Dias recentes (msdb):",        numMaxDiasRecente, "Backups no msdb mais antigos que isso não quebram a rotina");
            AdicionarNumerico(layout, 6, "Dias de busca (corrupção):",  numMaxDiasBusca, "Quantos ciclos anteriores buscar em caso de corrupção");
            AdicionarNumerico(layout, 7, "Cópias salvas (corrupção):",  numMaxCopias,    "Quantos ZIPs copiar para a pasta backup_salvo\\");

            Controls.Add(layout);
        }

        // ── Carregar / Salvar ────────────────────────────────────────
        public void Carregar(BackupSection cfg)
        {
            txtPastaBase.Text     = cfg.PastaBase;
            numMaxDiasZip.Value      = Math.Clamp(cfg.MaxDiasZip,      1, 365);
            numMaxDiasRecente.Value  = Math.Clamp(cfg.MaxDiasRecente,  1, 365);
            numMaxDiasBusca.Value = Math.Clamp(cfg.MaxDiasBusca,  1, 365);
            numMaxCopias.Value    = Math.Clamp(cfg.MaxCopias,     1, 20);
        }

        public void Salvar(BackupSection cfg)
        {
            cfg.PastaBase    = txtPastaBase.Text.Trim();
            cfg.MaxDiasZip      = (int)numMaxDiasZip.Value;
            cfg.MaxDiasRecente  = (int)numMaxDiasRecente.Value;
            cfg.MaxDiasBusca = (int)numMaxDiasBusca.Value;
            cfg.MaxCopias    = (int)numMaxCopias.Value;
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
        private static Label RotuloLinha(string texto) => new()
        {
            Text     = texto,
            AutoSize = true,
            Anchor   = AnchorStyles.Left | AnchorStyles.Top,
            Padding  = new Padding(0, 8, 0, 0),
        };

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

        private static NumericUpDown Numerico(int valor, string tooltip) => new()
        {
            Minimum = 1,
            Maximum = 365,
            Value   = valor,
            Width   = 70,
            Margin  = new Padding(0, 4, 0, 4),
        };

        private static void AdicionarNumerico(TableLayoutPanel t, int row, string label, NumericUpDown num, string dica)
        {
            t.Controls.Add(new Label
            {
                Text     = label,
                AutoSize = true,
                Anchor   = AnchorStyles.Left | AnchorStyles.Top,
                Padding  = new Padding(0, 8, 0, 0),
            }, 0, row);

            var painel = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true };
            painel.Controls.Add(num);
            painel.Controls.Add(new Label
            {
                Text      = dica,
                AutoSize  = true,
                ForeColor = Color.Gray,
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                Margin    = new Padding(8, 8, 0, 0),
            });

            t.Controls.Add(painel, 1, row);
            t.SetColumnSpan(painel, 2);
        }
    }
}
