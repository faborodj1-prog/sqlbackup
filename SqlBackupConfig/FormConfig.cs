using System.Text;

namespace SqlBackupConfig
{
    public class FormConfig : Form
    {
        private TabControl tabs;
        private readonly TabConexao     tabConexao     = new();
        private readonly TabAgendamento tabAgendamento = new();
        private readonly TabPastas      tabPastas      = new();
        private readonly TabManutencao  tabManutencao  = new();
        private readonly TabTeste       tabTeste       = new();
        private readonly TabMonitor     tabMonitor     = new();
        private readonly TabRestauracao tabRestauracao = new();
        private readonly TabAppConfig   tabAppConfig   = new();
        private readonly TabFuncoes     tabFuncoes     = new();

        // Barra de info de conexão automática (topo do form)
        private readonly Panel _painelConexao = new();
        private readonly Label _lblConexao    = new();

        public FormConfig()
        {
            // Necessário no .NET 6+ para usar encoding 850 (OEM/DOS usado pelo schtasks)
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            Text          = $"SqlBackup — Configurações  v{LerVersao()}";
            Size          = new Size(700, 640);
            MinimumSize   = new Size(700, 600);
            MaximizeBox   = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font          = new Font("Segoe UI", 9f);
            BackColor     = Color.FromArgb(248, 248, 248);

            ConstruirLayout();
            CarregarDados();
        }

        private static string LerVersao()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "version.txt");
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "?";
        }

        private void ConstruirLayout()
        {
            tabs = new TabControl
            {
                Dock    = DockStyle.Fill,
                Padding = new Point(12, 6),
            };

            var pgFuncoes     = new TabPage("⚡  Funcionalidades");
            pgFuncoes.Controls.Add(tabFuncoes);

            var pgConexao     = new TabPage("🗄  Banco de Dados");
            pgConexao.Controls.Add(tabConexao);

            var pgPastas      = new TabPage("📁  Pastas & Retenção");
            pgPastas.Controls.Add(tabPastas);

            var pgAgendamento = new TabPage("📅  Agendamento");
            pgAgendamento.Controls.Add(tabAgendamento);

            var pgManutencao  = new TabPage("🔧  Manutenção");
            pgManutencao.Controls.Add(tabManutencao);

            var pgMonitor     = new TabPage("📡  Monitor Remoto");
            pgMonitor.Controls.Add(tabMonitor);

            var pgTeste       = new TabPage("🧪  Teste & Log");
            pgTeste.Controls.Add(tabTeste);

            var pgRestauracao = new TabPage("🔄  Restauração");
            pgRestauracao.Controls.Add(tabRestauracao);

            var pgAppConfig = new TabPage("⚙  App Config");
            pgAppConfig.Controls.Add(tabAppConfig);

            // Sequência lógica de configuração:
            // 1. Banco de Dados  — primeiro conectar ao banco
            // 2. Pastas          — onde salvar os backups
            // 3. Agendamento     — quando e com que frequência
            // 4. Manutenção      — DBCC, índices, estratégia avançada
            // 5. Monitor Remoto  — envio de alertas e painel web
            // 6. Teste & Log     — validar a configuração feita
            // 7. Restauração     — uso eventual, fica por último
            tabs.TabPages.Add(pgFuncoes);   // 0. Funcionalidades — o que este servidor faz (Sim/Não)
            tabs.TabPages.Add(pgConexao);
            tabs.TabPages.Add(pgPastas);
            tabs.TabPages.Add(pgAgendamento);
            tabs.TabPages.Add(pgManutencao);
            tabs.TabPages.Add(pgMonitor);
            tabs.TabPages.Add(pgTeste);
            tabs.TabPages.Add(pgRestauracao);
            tabs.TabPages.Add(pgAppConfig);

            // ── Rodapé ───────────────────────────────────────────────
            var rodape = new Panel
            {
                Dock      = DockStyle.Bottom,
                Height    = 56,
                BackColor = Color.FromArgb(235, 235, 235),
                Padding   = new Padding(12, 10, 12, 10),
            };

            var btnSalvar = new Button
            {
                Text      = "💾  Salvar",
                Width     = 130,
                Height    = 34,
                BackColor = Color.FromArgb(0, 120, 215),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Dock      = DockStyle.Right,
                Margin    = new Padding(6, 0, 0, 0),
            };
            btnSalvar.FlatAppearance.BorderSize = 0;
            btnSalvar.Click += BtnSalvar_Click;

            var btnFechar = new Button
            {
                Text      = "✕  Fechar",
                Width     = 110,
                Height    = 34,
                BackColor = Color.FromArgb(200, 200, 200),
                ForeColor = Color.Black,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Dock      = DockStyle.Right,
            };
            btnFechar.FlatAppearance.BorderSize = 0;
            btnFechar.Click += (_, _) => Close();

            rodape.Controls.Add(btnSalvar);
            rodape.Controls.Add(btnFechar);

            // ── Barra de conexão automática (topo) ──────────────────
            _lblConexao.AutoSize  = false;
            _lblConexao.Dock      = DockStyle.Fill;
            _lblConexao.TextAlign = ContentAlignment.MiddleLeft;
            _lblConexao.Font      = new Font("Segoe UI", 8.5f);
            _lblConexao.ForeColor = Color.FromArgb(60, 60, 60);
            _lblConexao.Padding   = new Padding(10, 0, 0, 0);
            _lblConexao.Text      = "⏳  Verificando conexão...";

            _painelConexao.Dock      = DockStyle.Top;
            _painelConexao.Height    = 28;
            _painelConexao.BackColor = Color.FromArgb(225, 235, 245);
            _painelConexao.Controls.Add(_lblConexao);

            tabConexao.ConexaoTestada += AtualizarBarraConexao;

            Controls.Add(tabs);
            Controls.Add(rodape);
            Controls.Add(_painelConexao);
        }

        private void AtualizarBarraConexao(bool ok, string versao, string clienteInfo)
        {
            if (ok)
            {
                var versaoResumida = versao.Length > 60 ? versao[..60] + "…" : versao;
                var partes = new[] { $"🗄  {versaoResumida}", clienteInfo }
                    .Where(p => !string.IsNullOrWhiteSpace(p));
                _lblConexao.Text      = string.Join("   |   ", partes);
                _painelConexao.BackColor = Color.FromArgb(220, 245, 220);
                _lblConexao.ForeColor    = Color.FromArgb(0, 90, 0);
            }
            else
            {
                _lblConexao.Text         = "✘  Não foi possível conectar ao banco configurado";
                _painelConexao.BackColor = Color.FromArgb(250, 230, 220);
                _lblConexao.ForeColor    = Color.FromArgb(160, 40, 0);
            }
        }

        // ── Chaves que existem em duas abas: mantém os dois controles iguais ──
        private bool _sincronizando;
        private void SincronizarChavesEspelho()
        {
            void Par(CheckBox a, CheckBox b)
            {
                a.CheckedChanged += (_, _) => { if (_sincronizando) return; _sincronizando = true; b.Checked = a.Checked; _sincronizando = false; };
                b.CheckedChanged += (_, _) => { if (_sincronizando) return; _sincronizando = true; a.Checked = b.Checked; _sincronizando = false; };
            }
            if (_espelhoLigado) return;
            _espelhoLigado = true;
            Par(tabFuncoes.ChkDbcc,     tabManutencao.chkDbccAtivo);
            Par(tabFuncoes.ChkIndices,  tabManutencao.chkIndicesAtivo);
            Par(tabFuncoes.ChkXml,      tabMonitor.chkXmlAtivo);
            Par(tabFuncoes.ChkTelegram, tabMonitor.chkTelegram);
            Par(tabFuncoes.ChkMonitor,  tabMonitor.chkMonitor);
        }
        private bool _espelhoLigado;

        // ── Carregar / Salvar ────────────────────────────────────────
        private void CarregarDados()
        {
            var cfg = ConfigService.Carregar().Backup;
            tabConexao.Carregar(cfg);
            tabFuncoes.Carregar(cfg);
            SincronizarChavesEspelho();
            tabAgendamento.Carregar(cfg);
            tabPastas.Carregar(cfg);
            tabManutencao.Carregar(cfg);
            tabMonitor.Carregar(cfg);
            tabRestauracao.Carregar(cfg);
            tabAppConfig.Carregar(cfg);

            // Auto-teste de conexão ao abrir — só se houver credenciais configuradas
            if (File.Exists(ConfigService.ConfigPath) &&
                !string.IsNullOrWhiteSpace(cfg.Instance) &&
                !string.IsNullOrWhiteSpace(cfg.Usuario))
            {
                tabConexao.TestarConexaoAuto();
            }
            else
            {
                _lblConexao.Text         = "ℹ  Nenhuma configuração de conexão encontrada — configure a aba Banco de Dados";
                _painelConexao.BackColor = Color.FromArgb(240, 235, 200);
                _lblConexao.ForeColor    = Color.FromArgb(100, 80, 0);
            }
        }

        private void BtnSalvar_Click(object? s, EventArgs e)
        {
            if (!tabConexao.Validar())     return;
            if (!tabAgendamento.Validar()) return;
            if (!tabPastas.Validar())      return;
            if (!tabManutencao.Validar())  return;

            // ── Coleta configuração atual para validação inteligente ──
            var settingsPreview = ConfigService.Carregar();
            tabConexao.Salvar(settingsPreview.Backup);
            tabAgendamento.Salvar(settingsPreview.Backup);
            tabPastas.Salvar(settingsPreview.Backup);
            tabManutencao.Salvar(settingsPreview.Backup);
            tabMonitor.Salvar(settingsPreview.Backup);
            tabFuncoes.Salvar(settingsPreview.Backup);

            // ── Validação inteligente — sugestões, alertas e bloqueios ──
            var validacao = ConfigValidator.Validar(settingsPreview.Backup);
            if (validacao.Itens.Any())
            {
                using var formVal = new FormValidacao(validacao, (nomeAba, nomeCampo) =>
                {
                    // Navega para a aba correta e destaca o campo em vermelho
                    NavegarParaCampo(nomeAba, nomeCampo);
                });
                var dr = formVal.ShowDialog(this);
                // Se navegou para corrigir → não salva, usuário vai corrigir e salvar de novo
                if (formVal.DeveNavegar) return;
                if (dr != DialogResult.OK) return;
            }

            var settings = settingsPreview; // já preenchido e corrigido

            // 1. Persiste appsettings.json
            ConfigService.Salvar(settings);

            // 2. Atualiza a tarefa agendada no Windows com o novo intervalo.
            var statusAgendamento = AtualizarTarefaAgendada(settings.Backup);

            // 3. Ativa o SqlBackupTray.exe
            TrayManager.AtivarTray();

            // 4. Monta mensagem de confirmação
            var trayStatus = TrayManager.EstaRodando()
                ? "✔ Monitor ativo na bandeja do sistema"
                : "⚠ SqlBackupTray.exe não encontrado na mesma pasta";

            var autoStart = TrayManager.EstaNoAutoStart()
                ? "✔ Registrado para iniciar com o Windows"
                : "— Auto-start não configurado";

            MessageBox.Show(
                $"Configurações salvas com sucesso!\n\n" +
                $"  {statusAgendamento}\n" +
                $"  {trayStatus}\n" +
                $"  {autoStart}\n\n" +
                $"Arquivo: {ConfigService.ConfigPath}",
                "SqlBackup — Salvo",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        /// <summary>
        /// Cria ou atualiza a tarefa agendada no Windows Task Scheduler
        /// com o intervalo atual do appsettings.json.
        /// Quando o intervalo está diferente do configurado, EXCLUI e recria.
        /// Retorna uma linha de status para exibir na mensagem de confirmação.
        /// </summary>
        // ── Navegação inteligente da validação ───────────────────────
        private void NavegarParaCampo(string nomeAba, string nomeCampo)
        {
            // 1. Seleciona a aba correta
            foreach (TabPage pg in tabs.TabPages)
            {
                if (pg.Text.Trim() == nomeAba.Trim())
                {
                    tabs.SelectedTab = pg;
                    break;
                }
            }

            // 2. Destaca o campo — procura por Name ou Tag
            var aba = tabs.SelectedTab?.Controls.Count > 0 ? tabs.SelectedTab.Controls[0] : null;
            if (aba == null) return;

            var campos = EncontrarTodosCampos(aba, nomeCampo);
            if (!campos.Any()) return;

            // 3. Foca no primeiro campo encontrado
            var principal = campos.First();
            principal.Focus();

            // 4. Scroll até o campo (se estiver dentro de um Panel com scroll)
            ScrollAteCampo(principal);

            // 5. Destaque visual: fundo vermelho escuro em todos os campos relacionados
            var coresOriginais = campos.Select(c => (ctrl: c, cor: c.BackColor)).ToList();
            foreach (var c in campos)
                c.BackColor = Color.FromArgb(90, 20, 20);

            // 6. Pisca 3 vezes para chamar atenção
            int piscadas = 0;
            var timerPisca = new System.Windows.Forms.Timer { Interval = 300 };
            timerPisca.Tick += (s, e) =>
            {
                piscadas++;
                foreach (var c in campos)
                    c.BackColor = piscadas % 2 == 0
                        ? Color.FromArgb(90, 20, 20)
                        : Color.FromArgb(140, 30, 30);
                if (piscadas >= 6) timerPisca.Stop();
            };
            timerPisca.Start();

            // 7. Remove destaque após 5 segundos
            var timerReset = new System.Windows.Forms.Timer { Interval = 5000 };
            timerReset.Tick += (s, e) =>
            {
                foreach (var (ctrl, cor) in coresOriginais)
                    ctrl.BackColor = cor;
                timerReset.Stop();
                timerReset.Dispose();
                timerPisca.Dispose();
            };
            timerReset.Start();

            // 8. Mostra dica no título do form
            var tituloOriginal = Text;
            Text = $"⚠  Corrija: {nomeCampo} — {nomeAba}";
            var timerTitulo = new System.Windows.Forms.Timer { Interval = 5000 };
            timerTitulo.Tick += (s, e) => { Text = tituloOriginal; timerTitulo.Stop(); timerTitulo.Dispose(); };
            timerTitulo.Start();
        }

        private static void ScrollAteCampo(Control campo)
        {
            var parent = campo.Parent;
            while (parent != null)
            {
                if (parent is Panel p && p.AutoScroll)
                {
                    p.ScrollControlIntoView(campo);
                    return;
                }
                parent = parent.Parent;
            }
        }

        private static List<Control> EncontrarTodosCampos(Control container, string nomeCampo)
        {
            var resultado = new List<Control>();
            EncontrarCamposRec(container, nomeCampo, resultado);
            return resultado;
        }

        private static void EncontrarCamposRec(Control container, string nomeCampo, List<Control> resultado)
        {
            foreach (Control c in container.Controls)
            {
                if ((c.Name.Contains(nomeCampo, StringComparison.OrdinalIgnoreCase) ||
                     (c.Tag is string t && t.Contains(nomeCampo, StringComparison.OrdinalIgnoreCase))) &&
                    c is not Label && c is not Panel && c is not FlowLayoutPanel)
                {
                    resultado.Add(c);
                }
                EncontrarCamposRec(c, nomeCampo, resultado);
            }
        }

        private static Control? EncontrarCampo(Control container, string nomeCampo)
        {
            var lista = EncontrarTodosCampos(container, nomeCampo);
            return lista.FirstOrDefault();
        }

        private static string AtualizarTarefaAgendada(BackupSection cfg)
        {
            // Localiza o SqlBackup.exe na mesma pasta do Config
            var exeMotor = Path.Combine(AppContext.BaseDirectory, "SqlBackup.exe");

            // Tenta também a pasta pai (estrutura de desenvolvimento bin\Debug\...)
            if (!File.Exists(exeMotor))
            {
                var pai = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "SqlBackup.exe"));
                if (File.Exists(pai)) exeMotor = pai;
            }

            if (!File.Exists(exeMotor))
                return "⚠ SqlBackup.exe não encontrado — tarefa agendada não atualizada";

            var (ok, msg) = SchedulerService.CriarOuAtualizar(
                cfg.TaskName,
                exeMotor,
                cfg.IntervalHoras);

            return ok
                ? $"✔ Tarefa agendada atualizada — intervalo: {cfg.IntervalHoras}h"
                : $"⚠ Falha ao atualizar tarefa agendada: {msg.Split('\n')[0]}";
        }
    }
}