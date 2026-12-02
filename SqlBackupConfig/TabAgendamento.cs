using System.Diagnostics;
using System.ServiceProcess;

namespace SqlBackupConfig
{
    public class TabAgendamento : UserControl
    {
        // --- Dias incremental ---
        private CheckBox chkTodosInc = new();
        private readonly CheckBox[] chkDiasInc = new CheckBox[7];

        // --- Intervalo incremental ---
        private NumericUpDown numIntervalo = new();

        // --- Dias FULL ---
        private CheckBox chkTodosFull = new();
        private readonly CheckBox[] chkDiasFull = new CheckBox[7];
        private DateTimePicker dtpHoraFull     = new();
        private DateTimePicker dtpJanelaInicio = new();
        private DateTimePicker dtpJanelaFim    = new();

        // --- Dia lógico (v20: controlado por DiasFull + HoraFull) ---
        private Label lblInfoCiclo = new();

        // Modo de execução fixo: sempre Serviço Windows
        // O SqlBackupTray foi descontinuado — o Worker é o único agente.

        // --- Painel Serviço ---

        // --- Painel Serviço Windows (headless) ---
        private Panel  _painelServico      = new();
        private Label  _lblServicoStatus   = new();
        private Button _btnInstalar        = new();
        private Button _btnIniciar         = new();
        private Button _btnParar           = new();
        private Button _btnDesinstalar     = new();
        private Button _btnAtualizarStatus = new();

        private const string NomeServico = "SqlBackupService";
        private static readonly string[] Dias =
            { "Segunda","Terça","Quarta","Quinta","Sexta","Sábado","Domingo" };

        public TabAgendamento()
        {
            Dock       = DockStyle.Fill;
            Padding    = new Padding(16, 12, 16, 12);
            AutoScroll = true;
            BuildLayout();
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
                Padding       = new Padding(0),
            };

            // ── Dias do Incremental ──────────────────────────────────
            layout.Controls.Add(Titulo("Dias para Backup Incremental"));
            layout.Controls.Add(PainelDias(chkTodosInc, chkDiasInc,
                ChkTodosInc_Changed, AtualizarTodosInc));

            // ── Intervalo incremental ────────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Intervalo entre Backups Incrementais"));
            var linhaIntervalo = new FlowLayoutPanel
                { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 8) };
            numIntervalo = new NumericUpDown { Minimum = 1, Maximum = 24, Value = 2, Width = 65 };
            linhaIntervalo.Controls.Add(numIntervalo);
            linhaIntervalo.Controls.Add(new Label
                { Text = "hora(s)", Margin = new Padding(6, 4, 0, 0), AutoSize = true });
            layout.Controls.Add(linhaIntervalo);

            // ── Dias do FULL ─────────────────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Dias para Backup FULL"));
            layout.Controls.Add(new Label
            {
                Text      = "ℹ  Ao iniciar um dia de FULL, o ciclo anterior é fechado e compactado automaticamente.",
                ForeColor = Color.FromArgb(100, 100, 100),
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 4),
            });
            layout.Controls.Add(PainelDias(chkTodosFull, chkDiasFull,
                ChkTodosFull_Changed, AtualizarTodosFull));
            foreach (var c in chkDiasFull) c.Name = "DiasFull";

            var linhaHoraFull = new FlowLayoutPanel
                { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 4, 0, 8) };
            dtpHoraFull      = TimePicker("01:00"); dtpHoraFull.Name = "HoraFull";
            linhaHoraFull.Controls.Add(Lbl("Horário do FULL:"));
            linhaHoraFull.Controls.Add(dtpHoraFull);
            linhaHoraFull.Controls.Add(new Label
            {
                Text      = "  (define a hora de início do novo ciclo)",
                ForeColor = Color.Gray,
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(6, 5, 0, 0),
            });

            // ── Janela de FULL emergencial ────────────────────────────
            var linhaJanela = new FlowLayoutPanel
                { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 4, 0, 8) };
            layout.Controls.Add(linhaJanela);
            linhaJanela.Controls.Add(new Label
                { Text = "Janela FULL emergencial:", AutoSize = true,
                  TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 4, 6, 0) });
            dtpJanelaInicio = TimePicker("00:00"); dtpJanelaInicio.Name = "JanelaFull";
            dtpJanelaFim    = TimePicker("05:00"); dtpJanelaFim.Name    = "JanelaFull";
            linhaJanela.Controls.Add(dtpJanelaInicio);
            linhaJanela.Controls.Add(new Label
                { Text = " até ", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft,
                  Margin = new Padding(4, 4, 4, 0) });
            linhaJanela.Controls.Add(dtpJanelaFim);
            linhaJanela.Controls.Add(new Label
                { Text = "(FULL fora desta janela é bloqueado)", AutoSize = true,
                  TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(6, 4, 0, 0),
                  ForeColor = Color.FromArgb(100, 100, 100) });
            layout.Controls.Add(linhaHoraFull);

            // ── Início do Ciclo (v20 — informativo) ──────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Início do Ciclo"));
            lblInfoCiclo = new Label
            {
                Text      = "ℹ  O ciclo começa automaticamente no horário do FULL acima.\n" +
                            "   O dia lógico só avança quando um novo FULL é executado.\n" +
                            "   Incrementais correm até o próximo FULL planejado, independente do dia.",
                ForeColor = Color.FromArgb(0, 80, 160),
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 2, 0, 8),
            };
            layout.Controls.Add(lblInfoCiclo);

            // ── Serviço Windows (único modo suportado) ────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Agente de Execução — Serviço Windows"));
            layout.Controls.Add(new Label
            {
                Text      = "ℹ  SqlBackupWorker.exe é o único agente de execução.\n" +
                            "   Instale-o como Serviço Windows para que o backup rode\n" +
                            "   automaticamente, mesmo sem usuário logado.",
                ForeColor = Color.FromArgb(0, 80, 160),
                Font      = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 2, 0, 8),
            });

            // ── Painel Serviço ────────────────────────────────────────
            BuildPainelServico();
            layout.Controls.Add(_painelServico);

            Controls.Add(layout);
        }

        // ── Painel Serviço Windows ─────────────────────────────────────
        private void BuildPainelServico()
        {
            _painelServico = new Panel { Width = 560, AutoSize = true, Margin = new Padding(0) };
            var inner = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents  = false,
                AutoSize      = true,
                Dock          = DockStyle.Fill,
            };

            // Caixa de status
            var boxStatus = new Panel
            {
                Width       = 540,
                Height      = 44,
                BackColor   = Color.FromArgb(240, 244, 255),
                Margin      = new Padding(0, 4, 0, 8),
                BorderStyle = BorderStyle.FixedSingle,
            };
            _lblServicoStatus = new Label
            {
                Location  = new Point(10, 12),
                Size      = new Size(520, 20),
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                Text      = "⏳ Verificando serviço...",
                ForeColor = Color.FromArgb(50, 50, 150),
            };
            boxStatus.Controls.Add(_lblServicoStatus);
            inner.Controls.Add(boxStatus);

            // Botões de ação
            var linhaBtn = new FlowLayoutPanel
                { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };

            _btnInstalar        = BotaoAcao("⬇ Instalar Serviço",  Color.FromArgb(0, 100, 180), 140);
            _btnIniciar         = BotaoAcao("▶  Iniciar",          Color.FromArgb(16, 124, 16), 90);
            _btnParar           = BotaoAcao("⏹  Parar",            Color.FromArgb(160, 60,   0), 90);
            _btnDesinstalar     = BotaoAcao("✖  Desinstalar",      Color.FromArgb(140, 20,  20), 110);
            _btnAtualizarStatus = BotaoAcao("↻",                   Color.FromArgb(80, 80, 80),  36);

            _btnInstalar.Click        += (_, _) => InstalarServico();
            _btnIniciar.Click         += (_, _) => IniciarServico();
            _btnParar.Click           += (_, _) => PararServico();
            _btnDesinstalar.Click     += (_, _) => DesinstalarServico();
            _btnAtualizarStatus.Click += (_, _) => AtualizarStatusServico();

            linhaBtn.Controls.AddRange(new Control[]
                { _btnInstalar, _btnIniciar, _btnParar, _btnDesinstalar, _btnAtualizarStatus });
            inner.Controls.Add(linhaBtn);

            // ── Executar Agora (trigger manual — bypass do serviço) ──
            var btnExecAgora = BotaoAcao("▶  Executar Backup Agora", Color.FromArgb(0, 100, 60), 180);
            btnExecAgora.Margin = new Padding(0, 8, 0, 0);
            btnExecAgora.Click += BtnExecutarAgora_Click;
            inner.Controls.Add(btnExecAgora);

            inner.Controls.Add(new Label
            {
                Text      = "ℹ  SqlBackupWorker.exe é registrado como Serviço Windows (LocalSystem).\n" +
                            "   Inicia automaticamente com o Windows — não requer usuário logado.\n" +
                            "   'Executar Agora' dispara o motor imediatamente fora do agendamento.\n" +
                            "   O arquivo SqlBackupWorker.exe deve estar na mesma pasta que SqlBackupConfig.exe.",
                ForeColor = Color.FromArgb(50, 50, 150),
                Font      = new Font("Segoe UI", 8f, FontStyle.Italic),
                AutoSize  = true,
                Margin    = new Padding(0, 8, 0, 0),
            });

            _painelServico.Controls.Add(inner);
        }

        // ── Painel genérico de checkboxes de dias ─────────────────────
        private FlowLayoutPanel PainelDias(CheckBox chkTodos, CheckBox[] chkDias,
            EventHandler onTodos, EventHandler onDia)
        {
            var painel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents  = true,
                AutoSize      = true,
                Width         = 560,
                Margin        = new Padding(0, 0, 0, 4),
            };
            chkTodos.Text     = "Selecionar Todos";
            chkTodos.Font     = new Font("Segoe UI", 9f, FontStyle.Bold);
            chkTodos.AutoSize = true;
            chkTodos.Margin   = new Padding(0, 2, 20, 4);
            chkTodos.CheckedChanged += onTodos;
            painel.Controls.Add(chkTodos);
            for (int i = 0; i < 7; i++)
            {
                chkDias[i] = new CheckBox { Text = Dias[i], AutoSize = true, Margin = new Padding(0, 2, 16, 4) };
                chkDias[i].CheckedChanged += onDia;
                painel.Controls.Add(chkDias[i]);
            }
            return painel;
        }

        // ================================================================
        // CARREGAR / SALVAR
        // ================================================================
        public void Carregar(BackupSection cfg)
        {
            for (int i = 0; i < 7; i++)
                chkDiasInc[i].Checked = cfg.DiasIncremental.Contains(Dias[i]);
            AtualizarTodosInc(null, EventArgs.Empty);

            numIntervalo.Value = Math.Clamp(cfg.IntervalHoras, 1, 24);

            for (int i = 0; i < 7; i++)
                chkDiasFull[i].Checked = cfg.DiasFull.Contains(Dias[i]);
            AtualizarTodosFull(null, EventArgs.Empty);

            SetHora(dtpHoraFull,     cfg.HoraFull);
            SetHora(dtpJanelaInicio, cfg.JanelaFullInicio ?? "00:00");
            SetHora(dtpJanelaFim,    cfg.JanelaFullFim    ?? "05:00");

            // Sempre modo Serviço — atualiza o status exibido
            AtualizarStatusServico();
        }

        public void Salvar(BackupSection cfg)
        {
            cfg.DiasIncremental  = Dias.Where((_, i) => chkDiasInc[i].Checked).ToList();
            cfg.IntervalHoras    = (int)numIntervalo.Value;
            cfg.DiasFull         = Dias.Where((_, i) => chkDiasFull[i].Checked).ToList();
            cfg.HoraFull         = dtpHoraFull.Value.ToString("HH:mm");
            cfg.JanelaFullInicio = dtpJanelaInicio.Value.ToString("HH:mm");
            cfg.JanelaFullFim    = dtpJanelaFim.Value.ToString("HH:mm");
            cfg.ModoExecucao     = "Servico"; // único modo suportado
        }

        public bool Validar()
        {
            if (!chkDiasInc.Any(c => c.Checked))
            {
                MessageBox.Show("Selecione ao menos um dia para o backup incremental.",
                    "Agendamento", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (!chkDiasFull.Any(c => c.Checked))
            {
                MessageBox.Show("Selecione ao menos um dia para o backup FULL.",
                    "Agendamento", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        // ================================================================
        // STATUS DO SERVIÇO WINDOWS
        // ================================================================
        private void AtualizarStatusServico()
        {
            Task.Run(() =>
            {
                string texto;
                Color  cor;
                bool   instalado = false;
                bool   rodando   = false;

                try
                {
                    using var svc = new ServiceController(NomeServico);
                    var status = svc.Status; // lança InvalidOperationException se não instalado
                    instalado = true;
                    rodando   = status == ServiceControllerStatus.Running;
                    texto = status switch
                    {
                        ServiceControllerStatus.Running      => "✔  Serviço em execução",
                        ServiceControllerStatus.Stopped      => "⏹  Serviço instalado — parado",
                        ServiceControllerStatus.StartPending => "⏳  Iniciando serviço...",
                        ServiceControllerStatus.StopPending  => "⏳  Parando serviço...",
                        _                                    => $"Estado: {status}",
                    };
                    cor = rodando ? Color.FromArgb(0, 120, 0) : Color.FromArgb(140, 80, 0);
                }
                catch (InvalidOperationException)
                {
                    texto = "✘  Serviço não instalado  (clique em 'Instalar Serviço')";
                    cor   = Color.FromArgb(160, 0, 0);
                }
                catch (Exception ex)
                {
                    texto = $"⚠  Não foi possível verificar: {ex.Message}";
                    cor   = Color.FromArgb(140, 100, 0);
                }

                if (IsDisposed) return;
                var capInstalado = instalado;
                var capRodando   = rodando;
                BeginInvoke(() =>
                {
                    _lblServicoStatus.Text      = texto;
                    _lblServicoStatus.ForeColor = cor;
                    _btnInstalar.Enabled        = !capInstalado;
                    _btnIniciar.Enabled         = capInstalado && !capRodando;
                    _btnParar.Enabled           = capRodando;
                    _btnDesinstalar.Enabled     = capInstalado;
                    _btnAtualizarStatus.Enabled = true;
                });
            });
        }

        // ================================================================
        // AÇÕES DO SERVIÇO
        // ================================================================
        private void InstalarServico()
        {
            var workerPath = Path.Combine(AppContext.BaseDirectory, "SqlBackupWorker.exe");
            if (!File.Exists(workerPath))
            {
                MessageBox.Show(
                    $"SqlBackupWorker.exe não encontrado em:\n{AppContext.BaseDirectory}\n\n" +
                    "Certifique-se de copiar todos os arquivos para a pasta de instalação.",
                    "Arquivo Não Encontrado", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _lblServicoStatus.Text = "⏳ Instalando serviço...";
            _btnInstalar.Enabled   = false;

            Task.Run(() =>
            {
                // Remove TODAS as tarefas SqlBackup do Task Scheduler antes de instalar o serviço.
                // Evita que tarefas residuais de versões anteriores (modo Agendador) rodem
                // em paralelo com o serviço Windows, causando execuções duplicadas.
                LimparTarefasAgendadas();

                // Registra o serviço
                RunSc($"create {NomeServico} " +
                      $"binPath= \"{workerPath}\" " +
                      $"start= auto obj= LocalSystem " +
                      $"DisplayName= \"SqlBackup - Serviço de Backup\"");

                // Descrição no SCM
                RunSc($"description {NomeServico} " +
                      "\"Gerencia backups automáticos do SQL Server. Motor: SqlBackup.exe\"");

                // Recuperação automática em caso de falha (1ª: 1min · 2ª: 2min)
                RunSc($"failure {NomeServico} reset= 86400 " +
                      "actions= restart/60000/restart/120000");

                // Inicia imediatamente
                RunSc($"start {NomeServico}");

                Thread.Sleep(1500); // aguarda status propagar no SCM
                if (!IsDisposed)
                    BeginInvoke(AtualizarStatusServico);
            });
        }

        private void IniciarServico()
        {
            _btnIniciar.Enabled = false;
            Task.Run(() =>
            {
                RunSc($"start {NomeServico}");
                Thread.Sleep(1500);
                if (!IsDisposed) BeginInvoke(AtualizarStatusServico);
            });
        }

        private void PararServico()
        {
            if (MessageBox.Show(
                "Parar o serviço interromperá o agendamento automático de backup.\nDeseja continuar?",
                "Parar Serviço", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            _btnParar.Enabled = false;
            Task.Run(() =>
            {
                RunSc($"stop {NomeServico}");
                Thread.Sleep(2000);
                if (!IsDisposed) BeginInvoke(AtualizarStatusServico);
            });
        }

        private void DesinstalarServico()
        {
            if (MessageBox.Show(
                "Desinstalar o serviço removerá o agendamento automático permanentemente.\n\n" +
                "Para reativar, clique em 'Instalar Serviço' novamente.\nDeseja continuar?",
                "Desinstalar Serviço", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            _btnDesinstalar.Enabled = false;
            Task.Run(() =>
            {
                RunSc($"stop {NomeServico}");   // para se estiver rodando
                Thread.Sleep(1000);
                RunSc($"delete {NomeServico}"); // remove do SCM
                Thread.Sleep(1000);
                if (!IsDisposed) BeginInvoke(AtualizarStatusServico);
            });
        }

        // ── Executar Backup Agora (disparo manual — bypass do serviço) ──
        private void BtnExecutarAgora_Click(object? s, EventArgs e)
        {
            var exePath = Path.Combine(AppContext.BaseDirectory, "SqlBackup.exe");
            if (!File.Exists(exePath))
            {
                MessageBox.Show($"SqlBackup.exe não encontrado em:\n{AppContext.BaseDirectory}",
                    "Arquivo não encontrado", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(
                "Deseja iniciar o backup agora?\nO motor será executado imediatamente,\n" +
                "independente do agendamento do serviço.",
                "Executar Backup", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            try
            {
                Process.Start(new ProcessStartInfo(exePath)
                {
                    UseShellExecute  = false,
                    CreateNoWindow   = true,
                    WorkingDirectory = AppContext.BaseDirectory,
                });
                MessageBox.Show("Motor de backup iniciado!\nAcompanhe o resultado no monitor web ou nos logs.",
                    "Executar Agora", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Não foi possível iniciar o backup:\n{ex.Message}",
                    "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ── Helper: executa sc.exe sem janela ─────────────────────────
        private static void RunSc(string args)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("sc.exe", args)
                {
                    UseShellExecute = false,
                    CreateNoWindow  = true,
                })!;
                p.WaitForExit(15_000);
            }
            catch { /* sc.exe inacessível ou falha: ignora, AtualizarStatusServico mostrará o estado real */ }
        }

        // ── Helper: executa schtasks.exe sem janela ────────────────────
        private static string RunSchtasks(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks", args)
                {
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                };
                using var p = Process.Start(psi)!;
                var saida = p.StandardOutput.ReadToEnd();
                p.WaitForExit(15_000);
                return saida;
            }
            catch { return ""; }
        }

        /// <summary>
        /// Remove TODAS as tarefas do Task Scheduler cujo nome contenha "SqlBackup".
        /// Garante que não haja agendamentos residuais do modo antigo (Agendador) rodando
        /// em paralelo com o Serviço Windows recém-instalado.
        /// </summary>
        private static void LimparTarefasAgendadas()
        {
            try
            {
                var csv = RunSchtasks("/query /fo CSV /nh");
                if (string.IsNullOrWhiteSpace(csv)) return;

                foreach (var linha in csv.Split('\n'))
                {
                    var l = linha.Trim();
                    if (string.IsNullOrEmpty(l)) continue;
                    var partes = l.Split(',');
                    if (partes.Length == 0) continue;

                    // Primeira coluna: "Nome da Tarefa" (pode ter prefixo "\\Pasta\\")
                    var nome = partes[0].Trim('"', ' ');
                    if (nome.IndexOf("SqlBackup", StringComparison.OrdinalIgnoreCase) >= 0)
                        RunSchtasks($"/delete /tn \"{nome}\" /f");
                }
            }
            catch { /* falha silenciosa — não bloqueia a instalação do serviço */ }
        }

        // ── CheckBox Incremental ──────────────────────────────────────
        private void ChkTodosInc_Changed(object? s, EventArgs e)
        {
            foreach (var c in chkDiasInc) c.CheckedChanged -= AtualizarTodosInc;
            foreach (var c in chkDiasInc) c.Checked = chkTodosInc.Checked;
            foreach (var c in chkDiasInc) c.CheckedChanged += AtualizarTodosInc;
        }
        private void AtualizarTodosInc(object? s, EventArgs e)
        {
            chkTodosInc.CheckedChanged -= ChkTodosInc_Changed;
            chkTodosInc.Checked = chkDiasInc.All(c => c.Checked);
            chkTodosInc.CheckedChanged += ChkTodosInc_Changed;
        }

        // ── CheckBox FULL ─────────────────────────────────────────────
        private void ChkTodosFull_Changed(object? s, EventArgs e)
        {
            foreach (var c in chkDiasFull) c.CheckedChanged -= AtualizarTodosFull;
            foreach (var c in chkDiasFull) c.Checked = chkTodosFull.Checked;
            foreach (var c in chkDiasFull) c.CheckedChanged += AtualizarTodosFull;
        }
        private void AtualizarTodosFull(object? s, EventArgs e)
        {
            chkTodosFull.CheckedChanged -= ChkTodosFull_Changed;
            chkTodosFull.Checked = chkDiasFull.All(c => c.Checked);
            chkTodosFull.CheckedChanged += ChkTodosFull_Changed;
        }

        // ── Helpers visuais ───────────────────────────────────────────
        private static Label Titulo(string texto) => new()
        {
            Text      = texto,
            Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
            AutoSize  = true,
            Margin    = new Padding(0, 6, 0, 4),
            ForeColor = Color.FromArgb(30, 80, 160),
        };

        private static Label Separador() => new()
        {
            Width     = 560,
            Height    = 1,
            BackColor = Color.FromArgb(210, 210, 210),
            Margin    = new Padding(0, 10, 0, 8),
        };

        private static Label Lbl(string texto) => new()
            { Text = texto, AutoSize = true, Margin = new Padding(0, 5, 4, 0) };

        private static Button BotaoAcao(string texto, Color cor, int largura = 120)
        {
            var btn = new Button
            {
                Text      = texto,
                Width     = largura,
                Height    = 32,
                BackColor = cor,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 0, 6, 0),
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        private static DateTimePicker TimePicker(string hora)
        {
            var dtp = new DateTimePicker
            {
                Format       = DateTimePickerFormat.Custom,
                CustomFormat = "HH:mm",
                ShowUpDown   = true,
                Width        = 72,
                Margin       = new Padding(0, 2, 0, 2),
            };
            SetHora(dtp, hora);
            return dtp;
        }

        private static void SetHora(DateTimePicker dtp, string hora)
        {
            if (TimeSpan.TryParse(hora, out var t)) dtp.Value = DateTime.Today.Add(t);
        }
    }
}
