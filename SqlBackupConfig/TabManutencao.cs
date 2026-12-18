namespace SqlBackupConfig
{
    public class TabManutencao : UserControl
    {
        // --- Modo de manutenção ---
        private RadioButton rdoTradicional = new();
        private RadioButton rdoInteligente = new();

        // --- DBCC ---
        internal CheckBox       chkDbccAtivo = new();
        private ComboBox       cmbDiaDbcc  = new();
        private DateTimePicker dtpHoraDbcc = new();

        // --- Índices ---
        internal CheckBox       chkIndicesAtivo      = new();
        private ComboBox       cmbDiaIndices        = new();
        private DateTimePicker dtpHoraIndices       = new();
        private NumericUpDown  numThresholdAcao     = new();
        private NumericUpDown  numThresholdRebuild  = new();

        // --- Estratégia Recovery ---
        private NumericUpDown  numThresholdSimpleGB     = new();
        private NumericUpDown  numThresholdModificado   = new();

        // --- Shrink Log ---
        private NumericUpDown  numThresholdLogPercent = new();

        // --- Memória ---
        private NumericUpDown  numReservaMemoria      = new();

        private static readonly string[] Dias = { "Segunda","Terça","Quarta","Quinta","Sexta","Sábado","Domingo" };

        public TabManutencao()
        {
            Dock       = DockStyle.Fill;
            Padding    = new Padding(16, 12, 16, 12);
            AutoScroll = true;
            BuildLayout();
        }

        private void BuildLayout()
        {
            var layout = new FlowLayoutPanel
            {
                Dock          = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents  = false,
                AutoScroll    = true,
                Padding       = new Padding(0),
            };

            // ── Modo de manutenção ───────────────────────────────────
            var grpModo = new GroupBox
            {
                Text      = "Modo de Manutenção",
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Margin    = new Padding(0, 4, 0, 8),
                Padding   = new Padding(10, 4, 10, 8),
            };

            rdoTradicional = new RadioButton
            {
                Text     = "Tradicional — roda exatamente no dia e horário configurados",
                AutoSize = true,
                Checked  = true,
                Location = new Point(12, 24),
                Font     = new Font("Segoe UI", 9f),
            };

            rdoInteligente = new RadioButton
            {
                Text     = "Inteligente — verifica carga do servidor antes de iniciar;\n" +
                           "              adia se ocupado e força após 24h sem janela livre",
                AutoSize = true,
                Location = new Point(12, 50),
                Font     = new Font("Segoe UI", 9f),
            };

            grpModo.Controls.Add(rdoTradicional);
            grpModo.Controls.Add(rdoInteligente);
            layout.Controls.Add(grpModo);
            layout.Controls.Add(Separador());

            // ── DBCC CHECKDB ─────────────────────────────────────────
            chkDbccAtivo = new CheckBox
            {
                Text      = "Ativar DBCC CHECKDB — Verificação de Integridade",
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Checked   = true,
                Margin    = new Padding(0, 6, 0, 2),
            };
            layout.Controls.Add(chkDbccAtivo);

            var dicaDbcc = new Label
            {
                Text      = "ℹ  Roda apenas uma vez por semana no dia e horário configurados.\n" +
                            "   Verificação completa de consistência do banco de dados.",
                ForeColor = Color.FromArgb(100, 100, 100),
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 6),
            };
            layout.Controls.Add(dicaDbcc);

            var linhaDbcc = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
            cmbDiaDbcc  = ComboSemana("Sábado");
            cmbDiaDbcc.Name = "HoraDbcc";
            dtpHoraDbcc = TimePicker("23:00");
            dtpHoraDbcc.Name = "HoraDbcc";
            linhaDbcc.Controls.Add(Lbl("Dia da semana:"));
            linhaDbcc.Controls.Add(cmbDiaDbcc);
            linhaDbcc.Controls.Add(Lbl("   Horário:"));
            linhaDbcc.Controls.Add(dtpHoraDbcc);
            layout.Controls.Add(linhaDbcc);

            chkDbccAtivo.CheckedChanged += (_, _) =>
            {
                cmbDiaDbcc.Enabled  = chkDbccAtivo.Checked;
                dtpHoraDbcc.Enabled = chkDbccAtivo.Checked;
            };

            // ── Índices ──────────────────────────────────────────────
            layout.Controls.Add(Separador());

            chkIndicesAtivo = new CheckBox
            {
                Text      = "Ativar Reorganização de Índices",
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Checked   = true,
                Margin    = new Padding(0, 6, 0, 2),
            };
            layout.Controls.Add(chkIndicesAtivo);

            var dicaIdx = new Label
            {
                Text      = "ℹ  Analisa a fragmentação de cada índice e aplica a operação mais adequada:\n" +
                            "   • Abaixo do threshold de ação → ignora (fragmentação aceitável)\n" +
                            "   • Entre threshold de ação e rebuild → ALTER INDEX REORGANIZE (online, rápido)\n" +
                            "   • Acima do threshold de rebuild → ALTER INDEX REBUILD (mais eficaz)",
                ForeColor = Color.FromArgb(100, 100, 100),
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 8),
            };
            layout.Controls.Add(dicaIdx);

            // Dia + hora
            var linhaIdx = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
            cmbDiaIndices  = ComboSemana("Domingo");
            cmbDiaIndices.Name = "HoraIndices";
            dtpHoraIndices = TimePicker("02:00");
            dtpHoraIndices.Name = "HoraIndices";
            linhaIdx.Controls.Add(Lbl("Dia da semana:"));
            linhaIdx.Controls.Add(cmbDiaIndices);
            linhaIdx.Controls.Add(Lbl("   Horário:"));
            linhaIdx.Controls.Add(dtpHoraIndices);
            layout.Controls.Add(linhaIdx);

            chkIndicesAtivo.CheckedChanged += (_, _) =>
            {
                cmbDiaIndices.Enabled        = chkIndicesAtivo.Checked;
                dtpHoraIndices.Enabled       = chkIndicesAtivo.Checked;
                numThresholdAcao.Enabled     = chkIndicesAtivo.Checked;
                numThresholdRebuild.Enabled  = chkIndicesAtivo.Checked;
            };

            // Thresholds
            layout.Controls.Add(Titulo("Thresholds de Fragmentação"));

            numThresholdAcao    = Numerico(20, 1, 99);
            numThresholdRebuild = Numerico(30, 1, 99);

            // Garante que rebuild >= ação
            numThresholdAcao.ValueChanged += (_, _) =>
            {
                if (numThresholdRebuild.Value < numThresholdAcao.Value)
                    numThresholdRebuild.Value = numThresholdAcao.Value + 1;
            };

            var linhaThresholds = new TableLayoutPanel
            {
                AutoSize    = true,
                ColumnCount = 2,
                Margin      = new Padding(0, 4, 0, 4),
            };
            linhaThresholds.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
            linhaThresholds.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));

            linhaThresholds.Controls.Add(CriarBlocoThreshold(
                "Mínimo para agir",
                numThresholdAcao,
                "Fragmentação abaixo deste valor é ignorada",
                Color.FromArgb(230, 244, 255)), 0, 0);

            linhaThresholds.Controls.Add(CriarBlocoThreshold(
                "Mínimo para REBUILD",
                numThresholdRebuild,
                "Acima deste valor usa REBUILD em vez de REORGANIZE",
                Color.FromArgb(255, 244, 230)), 1, 0);

            layout.Controls.Add(linhaThresholds);

            // Diagrama visual
            layout.Controls.Add(CriarDiagrama());

            // ── Estratégia Recovery Model ────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Estratégia de Recovery Model"));

            var dicaEstrategia = new Label
            {
                Text      = "ℹ  Duas condições independentes definem a estratégia automaticamente:\n" +
                            "   • Banco ≥ Threshold GB        → FULL Recovery + LOG de transação\n" +
                            "   • Páginas modificadas ≥ Threshold% → FULL Recovery + LOG (alta escrita)\n" +
                            "   Qualquer condição verdadeira muda para FULL+LOG. A decisão é\n" +
                            "   documentada em estrategia.txt dentro da pasta do ciclo.\n" +
                            "   • Use 0 para desativar cada avaliação individualmente.",
                ForeColor = Color.FromArgb(100, 100, 100),
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 8),
            };
            layout.Controls.Add(dicaEstrategia);

            numThresholdSimpleGB = Numerico(30, 0, 9999);
            var linhaEst = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
            linhaEst.Controls.Add(Lbl("Threshold FULL Recovery (GB):"));
            linhaEst.Controls.Add(numThresholdSimpleGB);
            linhaEst.Controls.Add(new Label { Text = "GB  (0 = desativado)", AutoSize = true, Margin = new Padding(4, 5, 0, 0), ForeColor = Color.Gray });
            layout.Controls.Add(linhaEst);

            numThresholdModificado = Numerico(60, 0, 100);
            numThresholdModificado.Name = "ThresholdModificado";
            var linhaMod = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
            linhaMod.Controls.Add(Lbl("Threshold Alta Escrita (%):"));
            linhaMod.Controls.Add(numThresholdModificado);
            linhaMod.Controls.Add(new Label { Text = "% de páginas modificadas  (ex: 60 = diferencial seria > 60% do banco)  (0 = desativado)", AutoSize = true, Margin = new Padding(4, 5, 0, 0), ForeColor = Color.Gray });
            layout.Controls.Add(linhaMod);

            // ── Shrink automático do Log ─────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Shrink Automático do Log (modo SIMPLE)"));

            var dicaShrink = new Label
            {
                Text      = "ℹ  Executado junto ao FULL semanal, apenas quando banco está em SIMPLE.\n" +
                            "   Age se TamanhoLog > TamanhoDados × Threshold%.\n" +
                            "   Sequência: CHECKPOINT → BACKUP LOG TO NUL → DBCC SHRINKFILE\n" +
                            "   Falha no shrink gera alerta no Telegram e na API (backup não é afetado).\n" +
                            "   Use 0 para desativar.",
                ForeColor = Color.FromArgb(100, 100, 100),
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 8),
            };
            layout.Controls.Add(dicaShrink);

            numThresholdLogPercent = Numerico(30, 0, 9999);
            var linhaShrink = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
            linhaShrink.Controls.Add(Lbl("Agir se Log >"));
            linhaShrink.Controls.Add(numThresholdLogPercent);
            linhaShrink.Controls.Add(new Label { Text = "% dos dados  (ex: 30 = log > 30% dos dados)  (0 = desativado)", AutoSize = true, Margin = new Padding(4, 5, 0, 0), ForeColor = Color.Gray });
            layout.Controls.Add(linhaShrink);

            // ── Controle de Memória ──────────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Controle de Memória (Standard / Enterprise)"));

            var dicaMem = new Label
            {
                Text      = "ℹ  Ajusta 'max server memory' automaticamente em edições Standard/Enterprise.\n" +
                            "   Express é ignorado (limite de 10 GB é fixo no SQL Server).\n" +
                            "   Fórmula: max server memory = RAM total × Reserva%\n" +
                            "   Idempotente — só age se o valor atual estiver acima do limite.\n" +
                            "   PLE < 300s gera alerta de pressão de memória no Telegram e API.\n" +
                            "   Use 0 para desativar.",
                ForeColor = Color.FromArgb(100, 100, 100),
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 8),
            };
            layout.Controls.Add(dicaMem);

            numReservaMemoria = Numerico(50, 0, 95);
            var linhaMem = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
            linhaMem.Controls.Add(Lbl("Reserva para SQL Server:"));
            linhaMem.Controls.Add(numReservaMemoria);
            linhaMem.Controls.Add(new Label { Text = "% da RAM  (ex: 50 = metade da RAM | servidor dedicado: 80% | compartilhado: 40%)  (0 = desativado)", AutoSize = true, Margin = new Padding(4, 5, 0, 0), ForeColor = Color.Gray });
            layout.Controls.Add(linhaMem);

            Controls.Add(layout);
        }

        private Panel CriarBlocoThreshold(string titulo, NumericUpDown num, string dica, Color fundo)
        {
            var p = new Panel
            {
                Width     = 250,
                Height    = 80,
                BackColor = fundo,
                Margin    = new Padding(0, 0, 8, 0),
                Padding   = new Padding(10, 8, 10, 8),
            };
            p.Controls.Add(new Label { Text = titulo, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Location = new Point(10, 8), AutoSize = true });
            num.Location = new Point(10, 28);
            p.Controls.Add(num);
            p.Controls.Add(new Label { Text = "%", Location = new Point(78, 32), AutoSize = true });
            p.Controls.Add(new Label { Text = dica, Font = new Font("Segoe UI", 7.5f, FontStyle.Italic), ForeColor = Color.Gray, Location = new Point(10, 55), AutoSize = true });
            return p;
        }

        private Panel CriarDiagrama()
        {
            var p = new Panel
            {
                Width     = 520,
                Height    = 44,
                BackColor = Color.FromArgb(248, 248, 248),
                Margin    = new Padding(0, 8, 0, 0),
            };

            // Gradiente de cores representando fragmentação
            var segmentos = new[]
            {
                (0, 80,  Color.FromArgb(198,239,206), "0%"),
                (80, 160, Color.FromArgb(255,235,156), ""),
                (160, 240, Color.FromArgb(255,180,100), ""),
                (240, 320, Color.FromArgb(255,120,80),  "100%"),
            };

            p.Paint += (s, e) =>
            {
                var g = e.Graphics;
                foreach (var (x, w, c, lbl) in segmentos)
                    g.FillRectangle(new SolidBrush(c), x, 8, w, 18);

                // Labels das zonas
                g.DrawString("✔ Ignorar", new Font("Segoe UI", 7f), Brushes.DarkGreen,    10, 10);
                g.DrawString("↺ REORGANIZE", new Font("Segoe UI", 7f), Brushes.DarkOrange, 105, 10);
                g.DrawString("↻ REBUILD", new Font("Segoe UI", 7f), Brushes.DarkRed,      255, 10);

                // Marcadores dos thresholds
                int xAcao    = (int)(numThresholdAcao.Value    / 100m * 320);
                int xRebuild = (int)(numThresholdRebuild.Value / 100m * 320);

                g.DrawLine(new Pen(Color.DarkBlue, 2), xAcao,    6, xAcao,    30);
                g.DrawLine(new Pen(Color.DarkRed,  2), xRebuild, 6, xRebuild, 30);
                g.DrawString($"{numThresholdAcao.Value}%",    new Font("Segoe UI", 7f, FontStyle.Bold), Brushes.DarkBlue, xAcao - 8, 30);
                g.DrawString($"{numThresholdRebuild.Value}%", new Font("Segoe UI", 7f, FontStyle.Bold), Brushes.DarkRed,  xRebuild - 8, 30);
            };

            numThresholdAcao.ValueChanged    += (_, _) => p.Invalidate();
            numThresholdRebuild.ValueChanged += (_, _) => p.Invalidate();

            return p;
        }

        // ── Carregar / Salvar ────────────────────────────────────────
        public void Carregar(BackupSection cfg)
        {
            rdoInteligente.Checked = cfg.ManutencaoInteligente;
            rdoTradicional.Checked = !cfg.ManutencaoInteligente;

            var dbccAtivo    = !string.IsNullOrWhiteSpace(cfg.DiaSemanaDbcc);
            var indicesAtivo = !string.IsNullOrWhiteSpace(cfg.DiaSemanaIndices);

            chkDbccAtivo.Checked    = dbccAtivo;
            chkIndicesAtivo.Checked = indicesAtivo;

            SetCombo(cmbDiaDbcc,    dbccAtivo    ? cfg.DiaSemanaDbcc    : "Sábado");
            SetHora(dtpHoraDbcc,    dbccAtivo    ? cfg.HoraDbcc         : "23:00");
            SetCombo(cmbDiaIndices, indicesAtivo ? cfg.DiaSemanaIndices : "Domingo");
            SetHora(dtpHoraIndices, indicesAtivo ? cfg.HoraIndices      : "02:00");

            cmbDiaDbcc.Enabled  = dbccAtivo;
            dtpHoraDbcc.Enabled = dbccAtivo;
            cmbDiaIndices.Enabled       = indicesAtivo;
            dtpHoraIndices.Enabled      = indicesAtivo;
            numThresholdAcao.Enabled    = indicesAtivo;
            numThresholdRebuild.Enabled = indicesAtivo;

            numThresholdAcao.Value       = Math.Clamp(cfg.ThresholdFragmentacao,        1, 99);
            numThresholdRebuild.Value    = Math.Clamp(cfg.ThresholdRebuild,             1, 99);
            numThresholdSimpleGB.Value   = Math.Clamp(cfg.ThresholdSimpleGB,            0, 9999);
            numThresholdModificado.Value = Math.Clamp(cfg.ThresholdModificadoPercent,   0, 100);
            numThresholdLogPercent.Value = Math.Clamp(cfg.ThresholdLogPercent,          0, 9999);
            numReservaMemoria.Value      = Math.Clamp(cfg.ReservaMemoriaPercent,        0, 95);
        }

        public void Salvar(BackupSection cfg)
        {
            cfg.ManutencaoInteligente = rdoInteligente.Checked;
            cfg.DiaSemanaDbcc    = chkDbccAtivo.Checked    ? cmbDiaDbcc.Text    : "";
            cfg.HoraDbcc         = chkDbccAtivo.Checked    ? dtpHoraDbcc.Value.ToString("HH:mm")    : "";
            cfg.DiaSemanaIndices = chkIndicesAtivo.Checked ? cmbDiaIndices.Text : "";
            cfg.HoraIndices      = chkIndicesAtivo.Checked ? dtpHoraIndices.Value.ToString("HH:mm") : "";

            cfg.ThresholdFragmentacao        = (int)numThresholdAcao.Value;
            cfg.ThresholdRebuild             = (int)numThresholdRebuild.Value;
            cfg.ThresholdSimpleGB            = (int)numThresholdSimpleGB.Value;
            cfg.ThresholdModificadoPercent   = (int)numThresholdModificado.Value;
            cfg.ThresholdLogPercent          = (int)numThresholdLogPercent.Value;
            cfg.ReservaMemoriaPercent        = (int)numReservaMemoria.Value;
        }

        public bool Validar()
        {
            if (chkIndicesAtivo.Checked && numThresholdRebuild.Value <= numThresholdAcao.Value)
            {
                MessageBox.Show("O threshold de REBUILD deve ser maior que o threshold de ação.",
                    "Manutenção", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        // ── Helpers ──────────────────────────────────────────────────
        private static Label Titulo(string t) => new()
        {
            Text = t, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 80, 160), AutoSize = true,
            Margin = new Padding(0, 6, 0, 4),
        };

        private static Label Separador() => new()
        {
            Width = 520, Height = 1,
            BackColor = Color.FromArgb(210, 210, 210),
            Margin = new Padding(0, 10, 0, 8),
        };

        private static Label Lbl(string t) => new()
        { Text = t, AutoSize = true, Margin = new Padding(0, 5, 4, 0) };

        private static ComboBox ComboSemana(string sel)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, Margin = new Padding(0, 2, 0, 2) };
            c.Items.AddRange(Dias); SetCombo(c, sel); return c;
        }

        private static DateTimePicker TimePicker(string hora)
        {
            var d = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 72, Margin = new Padding(0, 2, 0, 2) };
            SetHora(d, hora); return d;
        }

        private static NumericUpDown Numerico(int val, int min, int max) => new()
        { Minimum = min, Maximum = max, Value = val, Width = 65, Margin = new Padding(0, 2, 0, 2) };

        private static void SetCombo(ComboBox c, string v) { int i = c.Items.IndexOf(v); c.SelectedIndex = i >= 0 ? i : 0; }
        private static void SetHora(DateTimePicker d, string h) { if (TimeSpan.TryParse(h, out var t)) d.Value = DateTime.Today.Add(t); }
    }
}
