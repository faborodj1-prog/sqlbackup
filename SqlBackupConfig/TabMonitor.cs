namespace SqlBackupConfig
{
    public class TabMonitor : UserControl
    {
        // ── Telegram ──────────────────────────────────────────────────
        internal CheckBox chkTelegram   = new();
        private TextBox  txtToken      = new();
        private TextBox  txtChatId     = new();
        private Button   btnTestar     = new();
        private Label    lblResultado  = new();

        // ── Monitor Web (Render) ──────────────────────────────────────
        internal CheckBox chkMonitor      = new();
        private TextBox  txtMonitorUrl   = new();
        private TextBox  txtApiKey       = new();
        private Button   btnTestarApi    = new();
        private Label    lblResultadoApi = new();

        // ── Monitor de XMLs ───────────────────────────────────────────
        internal CheckBox      chkXmlAtivo    = new();
        private TextBox       txtXmlUrl      = new();
        private TextBox       txtXmlApiKey   = new();
        private NumericUpDown numXmlInterval = new();
        private TextBox       txtXmlDataInicio = new();
        private NumericUpDown numXmlLimite   = new();
        private NumericUpDown numXmlRetencao = new();

        public TabMonitor()
        {
            Dock      = DockStyle.Fill;
            BackColor = Color.FromArgb(248, 248, 248);
            // SEM Padding aqui — o scroll panel vai cuidar disso
            ConstruirLayout();
        }

        private void ConstruirLayout()
        {
            // ── Painel de scroll que ocupa toda a aba ─────────────────
            var scroll = new Panel
            {
                Dock        = DockStyle.Fill,
                AutoScroll  = true,
                Padding     = new Padding(20, 16, 20, 16),
            };

            var layout = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents  = false,
                AutoSize      = true,
                AutoSizeMode  = AutoSizeMode.GrowAndShrink,
                Padding       = new Padding(0),
                // largura fixa menor que o scroll para não criar barra horizontal
                Width         = 620,
            };

            // ══════════════════════════════════════════════════════════
            // SEÇÃO 1 — TELEGRAM
            // ══════════════════════════════════════════════════════════
            layout.Controls.Add(Titulo("Monitor via Telegram Bot"));
            layout.Controls.Add(Dica(
                "Envia notificacoes de backup direto para o seu Telegram.\n" +
                "Inclui: status do backup, dados do cliente (CPF/CNPJ, razao social)\n" +
                "e tamanho do banco de dados (dados, log, % limite Express)."));

            layout.Controls.Add(Separador());
            chkTelegram = new CheckBox
            {
                Text      = "Habilitar notificacoes via Telegram",
                AutoSize  = true,
                Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Margin    = new Padding(0, 8, 0, 12),
                ForeColor = Color.FromArgb(0, 90, 160),
            };
            layout.Controls.Add(chkTelegram);

            layout.Controls.Add(Lbl("Token do Bot (obtido no BotFather)"));
            layout.Controls.Add(Dica("Ex: 123456789:ABCDefGhIJKlmNoPQRsTUVwxyZ"));
            txtToken = Txt("", 480);
            txtToken.PasswordChar = (char)9679;
            layout.Controls.Add(txtToken);

            var lnkMostrar = new LinkLabel
            {
                Text      = "mostrar / ocultar token",
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 8),
                LinkColor = Color.Gray,
            };
            lnkMostrar.LinkClicked += (_, _) =>
                txtToken.PasswordChar = txtToken.PasswordChar == '\0' ? (char)9679 : '\0';
            layout.Controls.Add(lnkMostrar);

            layout.Controls.Add(Lbl("Chat ID (seu chat pessoal ou grupo)"));
            layout.Controls.Add(Dica(
                "Para descobrir: envie /start para @userinfobot no Telegram.\n" +
                "Grupos: o chat_id comeca com -100... (ex: -1001234567890)"));
            txtChatId = Txt("", 320);
            layout.Controls.Add(txtChatId);

            layout.Controls.Add(Separador());
            btnTestar = new Button
            {
                Text      = "Enviar Mensagem de Teste",
                Width     = 230,
                Height    = 36,
                BackColor = Color.FromArgb(0, 136, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 4, 0, 8),
            };
            btnTestar.FlatAppearance.BorderSize = 0;
            btnTestar.Click += TestarTelegram;
            layout.Controls.Add(btnTestar);

            lblResultado = new Label
            {
                AutoSize    = true,
                Font        = new Font("Segoe UI", 9f),
                Margin      = new Padding(0, 0, 0, 12),
                ForeColor   = Color.Gray,
                Text        = "",
                MaximumSize = new Size(580, 0),
            };
            layout.Controls.Add(lblResultado);

            // ══════════════════════════════════════════════════════════
            // SEÇÃO 2 — MONITOR WEB (RENDER)
            // ══════════════════════════════════════════════════════════
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Monitor Web (Painel no Render)"));
            layout.Controls.Add(Dica(
                "Envia os dados de cada backup para a API no Render.com.\n" +
                "Permite visualizar historico, graficos e status em tempo real\n" +
                "pelo navegador em: https://sqlbackup-monitor.onrender.com"));

            layout.Controls.Add(Separador());
            chkMonitor = new CheckBox
            {
                Text      = "Habilitar envio para o Monitor Web",
                AutoSize  = true,
                Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Margin    = new Padding(0, 8, 0, 12),
                ForeColor = Color.FromArgb(0, 120, 60),
            };
            layout.Controls.Add(chkMonitor);

            layout.Controls.Add(Lbl("URL da API (ex: https://sqlbackup-monitor.onrender.com)"));
            txtMonitorUrl = Txt("https://sqlbackup-monitor.onrender.com", 500);
            layout.Controls.Add(txtMonitorUrl);

            layout.Controls.Add(Lbl("API Key (valor configurado no Render > Environment > API_KEY)"));
            txtApiKey = Txt("", 400);
            txtApiKey.PasswordChar = (char)9679;
            layout.Controls.Add(txtApiKey);

            var lnkMostrarKey = new LinkLabel
            {
                Text      = "mostrar / ocultar chave",
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 8),
                LinkColor = Color.Gray,
            };
            lnkMostrarKey.LinkClicked += (_, _) =>
                txtApiKey.PasswordChar = txtApiKey.PasswordChar == '\0' ? (char)9679 : '\0';
            layout.Controls.Add(lnkMostrarKey);

            layout.Controls.Add(Separador());
            btnTestarApi = new Button
            {
                Text      = "Testar Conexao com a API",
                Width     = 230,
                Height    = 36,
                BackColor = Color.FromArgb(0, 140, 70),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Margin    = new Padding(0, 4, 0, 8),
            };
            btnTestarApi.FlatAppearance.BorderSize = 0;
            btnTestarApi.Click += TestarMonitorApi;
            layout.Controls.Add(btnTestarApi);

            lblResultadoApi = new Label
            {
                AutoSize    = true,
                Font        = new Font("Segoe UI", 9f),
                Margin      = new Padding(0, 0, 0, 12),
                ForeColor   = Color.Gray,
                Text        = "",
                MaximumSize = new Size(580, 0),
            };
            layout.Controls.Add(lblResultadoApi);

            // ══════════════════════════════════════════════════════════
            // SEÇÃO 3 — MONITOR DE XMLs (NF-e / NFC-e)
            // ══════════════════════════════════════════════════════════
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Monitor de XMLs (NF-e / NFC-e)"));
            layout.Controls.Add(Dica(
                "Sincroniza automaticamente os XMLs de NF-e e NFC-e com o painel do contador.\n" +
                "Os XMLs sao armazenados localmente (SQLite) e enviados ao monitor em background.\n" +
                "Contadores acessam o painel com login proprio para baixar os XMLs."));

            chkXmlAtivo = new CheckBox
            {
                Text    = "Ativar sincronizacao de XMLs",
                AutoSize = true,
                Font    = new Font("Segoe UI", 9f),
                Margin  = new Padding(0, 8, 0, 4),
            };
            layout.Controls.Add(chkXmlAtivo);

            layout.Controls.Add(Separador());
            layout.Controls.Add(Lbl("URL do Monitor de XMLs (ex: https://sqlxmlmonitor.onrender.com)"));
            txtXmlUrl = Txt("", 500);
            layout.Controls.Add(txtXmlUrl);

            layout.Controls.Add(Lbl("API Key do Monitor de XMLs"));
            txtXmlApiKey = Txt("", 400);
            txtXmlApiKey.PasswordChar = (char)9679;
            var lnkMostrarXml = new LinkLabel
            {
                Text      = "mostrar / ocultar chave",
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 8),
                LinkColor = Color.Gray,
            };
            lnkMostrarXml.LinkClicked += (_, _) =>
                txtXmlApiKey.PasswordChar = txtXmlApiKey.PasswordChar == '\0' ? (char)9679 : '\0';
            layout.Controls.Add(txtXmlApiKey);
            layout.Controls.Add(lnkMostrarXml);

            layout.Controls.Add(Lbl("Intervalo de sincronizacao (minutos)"));
            layout.Controls.Add(Dica("O painel do administrador tambem pode alterar este intervalo remotamente."));
            numXmlInterval = new NumericUpDown
            {
                Minimum  = 1,
                Maximum  = 1440,
                Value    = 15,
                Width    = 80,
                Margin   = new Padding(0, 2, 0, 6),
                Font     = new Font("Segoe UI", 9f),
            };
            layout.Controls.Add(numXmlInterval);

            layout.Controls.Add(Lbl("Data de inicio da importacao (yyyy-MM-dd; vazio = ultimos 3 meses)"));
            txtXmlDataInicio = Txt("", 120);
            layout.Controls.Add(txtXmlDataInicio);

            layout.Controls.Add(Lbl("Limite de XMLs por rodada"));
            layout.Controls.Add(Dica("Maximo de XMLs capturados/enviados por execucao. Recomendado: 500."));
            numXmlLimite = new NumericUpDown
            {
                Minimum  = 10,
                Maximum  = 10000,
                Value    = 500,
                Width    = 100,
                Increment = 100,
                Margin   = new Padding(0, 2, 0, 6),
                Font     = new Font("Segoe UI", 9f),
            };
            layout.Controls.Add(numXmlLimite);

            layout.Controls.Add(Lbl("Retencao no monitor (dias)"));
            layout.Controls.Add(Dica("Dias que os XMLs ficam disponiveis no monitor antes de serem excluidos automaticamente."));
            numXmlRetencao = new NumericUpDown
            {
                Minimum  = 1,
                Maximum  = 365,
                Value    = 15,
                Width    = 80,
                Margin   = new Padding(0, 2, 0, 6),
                Font     = new Font("Segoe UI", 9f),
            };
            layout.Controls.Add(numXmlRetencao);

            scroll.Controls.Add(layout);
            Controls.Add(scroll);
        }

        // ── Testar Telegram ───────────────────────────────────────────
        private async void TestarTelegram(object? s, EventArgs e)
        {
            lblResultado.ForeColor = Color.Gray;
            lblResultado.Text      = "Enviando...";
            btnTestar.Enabled      = false;
            try
            {
                var token  = txtToken.Text.Trim();
                var chatId = txtChatId.Text.Trim();
                if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId))
                {
                    lblResultado.ForeColor = Color.OrangeRed;
                    lblResultado.Text      = "Preencha o Token e o Chat ID antes de testar.";
                    return;
                }
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var texto = $"SqlBackup - Teste OK\n{DateTime.Now:dd/MM/yyyy HH:mm:ss}\nConexao com o bot configurada com sucesso!";
                var textoJson = texto.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");
                var json = $"{{\"chat_id\":\"{chatId}\",\"text\":\"{textoJson}\"}}";
                using var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync($"https://api.telegram.org/bot{token}/sendMessage", content);
                if (resp.IsSuccessStatusCode)
                {
                    lblResultado.ForeColor = Color.FromArgb(16, 124, 16);
                    lblResultado.Text      = "Mensagem enviada! Verifique seu Telegram.";
                }
                else
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    lblResultado.ForeColor = Color.FromArgb(196, 43, 28);
                    lblResultado.Text      = $"Erro HTTP {(int)resp.StatusCode}: {body}";
                }
            }
            catch (Exception ex)
            {
                lblResultado.ForeColor = Color.FromArgb(196, 43, 28);
                lblResultado.Text      = $"Erro: {ex.Message}";
            }
            finally { btnTestar.Enabled = true; }
        }

        // ── Testar API Monitor ────────────────────────────────────────
        private async void TestarMonitorApi(object? s, EventArgs e)
        {
            lblResultadoApi.ForeColor = Color.Gray;
            lblResultadoApi.Text      = "Testando...";
            btnTestarApi.Enabled      = false;
            try
            {
                var url    = txtMonitorUrl.Text.Trim().TrimEnd('/');
                var apiKey = txtApiKey.Text.Trim();
                if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(apiKey))
                {
                    lblResultadoApi.ForeColor = Color.OrangeRed;
                    lblResultadoApi.Text      = "Preencha a URL e a API Key antes de testar.";
                    return;
                }

                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                var json = $"{{" +
                    $"\"DataExecucao\":\"{DateTime.Now:O}\"," +
                    $"\"ClienteNome\":\"Teste\"," +
                    $"\"ClienteCNPJ\":\"\"," +
                    $"\"BancoNome\":\"_teste_\"," +
                    $"\"TipoBackup\":\"OK\"," +
                    $"\"Status\":\"Teste de conexao via SqlBackupConfig\"," +
                    $"\"NomeArquivo\":\"\"," +
                    $"\"Ciclo\":\"\"," +
                    $"\"Servidor\":\"\"," +
                    $"\"Edicao\":\"\"," +
                    $"\"Versao\":\"\"," +
                    $"\"Recovery\":\"\"," +
                    $"\"TamanhoDadosGB\":0," +
                    $"\"TamanhoLogGB\":0," +
                    $"\"PercentualExpress\":0," +
                    $"\"StatusLimite\":\"\"," +
                    $"\"IntervalHoras\":0," +
                    $"\"ProximaExecucao\":\"{DateTime.Now:O}\"" +
                    $"}}";

                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, url + "/api/backup");
                req.Headers.Add("X-Api-Key", apiKey);
                req.Content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");

                var resp = await http.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    lblResultadoApi.ForeColor = Color.FromArgb(16, 124, 16);
                    lblResultadoApi.Text      = "Conexao OK! Evento de teste registrado na API.";
                }
                else
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    lblResultadoApi.ForeColor = Color.FromArgb(196, 43, 28);
                    lblResultadoApi.Text      = $"Erro HTTP {(int)resp.StatusCode}: {body}";
                }
            }
            catch (Exception ex)
            {
                lblResultadoApi.ForeColor = Color.FromArgb(196, 43, 28);
                lblResultadoApi.Text      = $"Erro: {ex.Message}";
            }
            finally { btnTestarApi.Enabled = true; }
        }

        // ── Carregar / Salvar ─────────────────────────────────────────
        public void Carregar(BackupSection cfg)
        {
            var telegramVirgin  = string.IsNullOrWhiteSpace(cfg.TelegramToken);
            txtToken.Text       = telegramVirgin
                                  ? "8703172166:AAHkSbFjPFcoSHvOZZDDNNWI1R7T_FEAeV0"
                                  : cfg.TelegramToken;
            txtChatId.Text      = string.IsNullOrWhiteSpace(cfg.TelegramChatId)
                                  ? "1153152092"
                                  : cfg.TelegramChatId;
            chkTelegram.Checked = telegramVirgin || cfg.TelegramAtivo;

            var monitorVirgin   = string.IsNullOrWhiteSpace(cfg.MonitorApiKey);
            chkMonitor.Checked  = monitorVirgin || cfg.MonitorAtivo;
            txtMonitorUrl.Text  = string.IsNullOrWhiteSpace(cfg.MonitorUrl)
                                  ? "https://sqlbackup-monitor.onrender.com"
                                  : cfg.MonitorUrl;
            txtApiKey.Text      = monitorVirgin ? "backup@2026!" : cfg.MonitorApiKey;

            chkXmlAtivo.Checked  = cfg.XmlSyncAtivo;
            txtXmlUrl.Text       = cfg.XmlMonitorUrl;
            txtXmlApiKey.Text    = cfg.XmlMonitorApiKey;
            numXmlInterval.Value = cfg.XmlSyncIntervalMinutos > 0 ? cfg.XmlSyncIntervalMinutos : 15;
            txtXmlDataInicio.Text = cfg.XmlSyncDataInicio;
            numXmlLimite.Value   = cfg.XmlSyncLimitePorRodada > 0 ? cfg.XmlSyncLimitePorRodada : 500;
            numXmlRetencao.Value = cfg.XmlSyncRetencaoDias > 0 ? cfg.XmlSyncRetencaoDias : 15;
        }

        public void Salvar(BackupSection cfg)
        {
            cfg.TelegramAtivo  = chkTelegram.Checked;
            cfg.TelegramToken  = txtToken.Text.Trim();
            cfg.TelegramChatId = txtChatId.Text.Trim();

            cfg.MonitorAtivo   = chkMonitor.Checked;
            cfg.MonitorUrl     = txtMonitorUrl.Text.Trim();
            cfg.MonitorApiKey  = txtApiKey.Text.Trim();

            cfg.XmlSyncAtivo             = chkXmlAtivo.Checked;
            cfg.XmlMonitorUrl            = txtXmlUrl.Text.Trim();
            cfg.XmlMonitorApiKey         = txtXmlApiKey.Text.Trim();
            cfg.XmlSyncIntervalMinutos   = (int)numXmlInterval.Value;
            cfg.XmlSyncDataInicio        = txtXmlDataInicio.Text.Trim();
            cfg.XmlSyncLimitePorRodada   = (int)numXmlLimite.Value;
            cfg.XmlSyncRetencaoDias      = (int)numXmlRetencao.Value;
        }

        // ── UI helpers ────────────────────────────────────────────────
        private static Label Titulo(string t) => new()
        {
            Text      = t,
            AutoSize  = true,
            Font      = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 30, 30),
            Margin    = new Padding(0, 10, 0, 4),
        };
        private static Label Lbl(string t) => new()
        {
            Text      = t,
            AutoSize  = true,
            ForeColor = Color.FromArgb(80, 80, 80),
            Margin    = new Padding(0, 6, 0, 2),
        };
        private static Label Dica(string t) => new()
        {
            Text        = t,
            AutoSize    = true,
            ForeColor   = Color.FromArgb(100, 100, 100),
            Font        = new Font("Segoe UI", 8.5f, FontStyle.Italic),
            MaximumSize = new Size(600, 0),
            Margin      = new Padding(0, 2, 0, 8),
        };
        private static TextBox Txt(string placeholder, int w) => new()
        {
            Width       = w,
            Height      = 26,
            Font        = new Font("Segoe UI", 9f),
            Text        = placeholder,
            Margin      = new Padding(0, 2, 0, 6),
            BorderStyle = BorderStyle.FixedSingle,
        };
        private static Panel Separador() => new()
        {
            Height    = 1,
            Width     = 600,
            BackColor = Color.FromArgb(210, 210, 210),
            Margin    = new Padding(0, 10, 0, 10),
        };
    }
}