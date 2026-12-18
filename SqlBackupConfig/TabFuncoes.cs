namespace SqlBackupConfig
{
    /// <summary>
    /// Aba "Funcionalidades": o técnico escolhe o que este servidor faz (Sim/Não).
    /// Padrão: tudo ligado. Ex.: servidor só com XML, ou manutenção + XML sem backup.
    ///
    /// Chaves de outras abas (Telegram, Monitor, XML, DBCC, Índices) aparecem aqui como
    /// espelho — o FormConfig mantém os dois controles sincronizados.
    /// </summary>
    public class TabFuncoes : UserControl
    {
        // ── Backup ────────────────────────────────────────────────────
        internal CheckBox ChkBackup      = new();
        private  CheckBox chkCompactar   = new();
        private  CheckBox chkLimpezaZip  = new();
        private  CheckBox chkVerificar   = new();
        private  CheckBox chkEspaco      = new();

        // ── Manutenção ────────────────────────────────────────────────
        internal CheckBox ChkManutencao  = new();
        internal CheckBox ChkDbcc        = new();   // espelho de TabManutencao
        internal CheckBox ChkIndices     = new();   // espelho de TabManutencao
        private  CheckBox chkShrink      = new();
        private  CheckBox chkMemoria     = new();

        // ── Monitoramento / integrações ───────────────────────────────
        internal CheckBox ChkXml         = new();   // espelho de TabMonitor
        internal CheckBox ChkTelegram    = new();   // espelho de TabMonitor
        internal CheckBox ChkMonitor     = new();   // espelho de TabMonitor
        private  CheckBox chkAlertas     = new();
        private  CheckBox chkConfigRemota = new();
        private  CheckBox chkAppConfig   = new();
        private  CheckBox chkAutoUpdate  = new();

        private Label lblResumo = new();

        public TabFuncoes()
        {
            Dock      = DockStyle.Fill;
            BackColor = Color.FromArgb(248, 248, 248);
            ConstruirLayout();
        }

        private void ConstruirLayout()
        {
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(20, 16, 20, 16) };
            var layout = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents  = false,
                AutoSize      = true,
                AutoSizeMode  = AutoSizeMode.GrowAndShrink,
                Width         = 640,
            };

            layout.Controls.Add(Titulo("Funcionalidades deste servidor"));
            layout.Controls.Add(Dica(
                "Escolha o que este servidor faz. Tudo vem ligado por padrão.\n" +
                "Ex.: um servidor pode fazer manutenção e enviar XMLs sem fazer backup."));

            // Perfis rápidos
            var perfis = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 4, 0, 6) };
            perfis.Controls.Add(Perfil("Tudo ligado",            () => Aplicar(backup: true,  manut: true,  xml: true)));
            perfis.Controls.Add(Perfil("Sem backup",             () => Aplicar(backup: false, manut: true,  xml: true)));
            perfis.Controls.Add(Perfil("Só XML",                 () => Aplicar(backup: false, manut: false, xml: true)));
            perfis.Controls.Add(Perfil("Só backup",              () => Aplicar(backup: true,  manut: true,  xml: false)));
            layout.Controls.Add(perfis);

            lblResumo = new Label { AutoSize = true, Margin = new Padding(0, 0, 0, 6), Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
            layout.Controls.Add(lblResumo);

            // ── BACKUP ────────────────────────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Backup"));
            ChkBackup = Mestre("Fazer backup do banco (FULL, diferencial e LOG)");
            layout.Controls.Add(ChkBackup);
            chkCompactar  = Sub("Compactar o ciclo anterior em ZIP");
            chkLimpezaZip = Sub("Apagar ZIPs antigos (retenção da aba Pastas)");
            chkVerificar  = Sub("Verificar cada backup (RESTORE VERIFYONLY)");
            chkEspaco     = Sub("Abortar o backup se faltar espaço em disco");
            foreach (var c in new[] { chkCompactar, chkLimpezaZip, chkVerificar, chkEspaco }) layout.Controls.Add(c);
            ChkBackup.CheckedChanged += (_, _) =>
            {
                foreach (var c in new[] { chkCompactar, chkVerificar, chkEspaco }) c.Enabled = ChkBackup.Checked;
                AtualizarResumo();
            };

            // ── MANUTENÇÃO ────────────────────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Manutenção do banco"));
            ChkManutencao = Mestre("Executar manutenções (liga/desliga todas)");
            layout.Controls.Add(ChkManutencao);
            ChkDbcc   = Sub("Verificação de integridade (DBCC CHECKDB) — dia/hora na aba Manutenção");
            ChkIndices = Sub("Reorganização/rebuild de índices — dia/hora na aba Manutenção");
            chkShrink = Sub("Encolher o log quando inflado (roda junto com o backup)");
            chkMemoria = Sub("Ajustar a memória máxima do SQL Server");
            foreach (var c in new[] { ChkDbcc, ChkIndices, chkShrink, chkMemoria }) layout.Controls.Add(c);
            ChkManutencao.CheckedChanged += (_, _) =>
            {
                foreach (var c in new[] { ChkDbcc, ChkIndices, chkShrink, chkMemoria }) c.Enabled = ChkManutencao.Checked;
                AtualizarResumo();
            };

            // ── ENVIO / INTEGRAÇÕES ───────────────────────────────────
            layout.Controls.Add(Separador());
            layout.Controls.Add(Titulo("Envio e integrações"));
            ChkXml      = Mestre("Capturar e enviar XMLs fiscais (NF-e / NFC-e) ao monitor");
            ChkTelegram = Sub("Enviar notificações pelo Telegram", recuo: false);
            ChkMonitor  = Sub("Enviar eventos ao painel do monitor online", recuo: false);
            chkAlertas  = Sub("Gerar alertas (tamanho, escrita, disco, logs do ciclo)", recuo: false);
            chkConfigRemota = Sub("Aceitar configuração enviada pelo painel online", recuo: false);
            chkAppConfig    = Sub("Sincronizar configurações do sistema (TOTAL_CONFIG) com o painel", recuo: false);
            chkAutoUpdate   = Sub("Atualizar este programa automaticamente (1× ao dia)", recuo: false);
            foreach (var c in new Control[] { ChkXml, ChkTelegram, ChkMonitor, chkAlertas, chkConfigRemota, chkAppConfig, chkAutoUpdate })
                layout.Controls.Add(c);
            ChkXml.CheckedChanged += (_, _) => AtualizarResumo();

            layout.Controls.Add(Dica(
                "Atenção: desligar \"Aceitar configuração enviada pelo painel online\" impede que o painel\n" +
                "religue funções à distância — esta chave só pode ser alterada aqui, neste servidor."));

            scroll.Controls.Add(layout);
            Controls.Add(scroll);
        }

        // ── Carregar / Salvar ─────────────────────────────────────────
        public void Carregar(BackupSection cfg)
        {
            ChkBackup.Checked       = cfg.BackupAtivo;
            chkCompactar.Checked    = cfg.CompactarCicloAtivo;
            chkLimpezaZip.Checked   = cfg.LimpezaZipAtiva;
            chkVerificar.Checked    = cfg.VerificarBackupAtivo;
            chkEspaco.Checked       = cfg.VerificarEspacoAtivo;

            ChkManutencao.Checked   = cfg.ManutencaoAtiva;
            ChkDbcc.Checked         = !string.IsNullOrWhiteSpace(cfg.DiaSemanaDbcc);
            ChkIndices.Checked      = !string.IsNullOrWhiteSpace(cfg.DiaSemanaIndices);
            chkShrink.Checked       = cfg.ShrinkLogAtivo;
            chkMemoria.Checked      = cfg.MemoriaAtiva;

            ChkXml.Checked          = cfg.XmlSyncAtivo;
            ChkTelegram.Checked     = cfg.TelegramAtivo;
            ChkMonitor.Checked      = cfg.MonitorAtivo;
            chkAlertas.Checked      = cfg.AlertasAtivo;
            chkConfigRemota.Checked = cfg.ConfigRemotaAtiva;
            chkAppConfig.Checked    = cfg.AppConfigSyncAtivo;
            chkAutoUpdate.Checked   = cfg.AutoUpdateAtivo;

            // força o estado habilitado/desabilitado dos itens dependentes
            ChkBackup.Checked = !ChkBackup.Checked; ChkBackup.Checked = cfg.BackupAtivo;
            ChkManutencao.Checked = !ChkManutencao.Checked; ChkManutencao.Checked = cfg.ManutencaoAtiva;
            AtualizarResumo();
        }

        /// <summary>Grava só as chaves próprias desta aba; as espelhadas são gravadas pelas abas de origem.</summary>
        public void Salvar(BackupSection cfg)
        {
            cfg.BackupAtivo          = ChkBackup.Checked;
            cfg.CompactarCicloAtivo  = chkCompactar.Checked;
            cfg.LimpezaZipAtiva      = chkLimpezaZip.Checked;
            cfg.VerificarBackupAtivo = chkVerificar.Checked;
            cfg.VerificarEspacoAtivo = chkEspaco.Checked;
            cfg.ManutencaoAtiva      = ChkManutencao.Checked;
            cfg.ShrinkLogAtivo       = chkShrink.Checked;
            cfg.MemoriaAtiva         = chkMemoria.Checked;
            cfg.AlertasAtivo         = chkAlertas.Checked;
            cfg.ConfigRemotaAtiva    = chkConfigRemota.Checked;
            cfg.AppConfigSyncAtivo   = chkAppConfig.Checked;
            cfg.AutoUpdateAtivo      = chkAutoUpdate.Checked;
        }

        // ── Perfis rápidos ────────────────────────────────────────────
        private void Aplicar(bool backup, bool manut, bool xml)
        {
            ChkBackup.Checked     = backup;
            ChkManutencao.Checked = manut;
            ChkXml.Checked        = xml;
        }

        private void AtualizarResumo()
        {
            string Sim(bool b) => b ? "✔" : "✘";
            lblResumo.Text      = $"Este servidor:  Backup {Sim(ChkBackup.Checked)}   Manutenção {Sim(ChkManutencao.Checked)}   XML {Sim(ChkXml.Checked)}";
            lblResumo.ForeColor = (ChkBackup.Checked && ChkManutencao.Checked && ChkXml.Checked)
                ? Color.FromArgb(0, 120, 60) : Color.FromArgb(160, 90, 0);
        }

        // ── Helpers visuais ───────────────────────────────────────────
        private static CheckBox Mestre(string t) => new()
        {
            Text = t, AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(0, 90, 160), Margin = new Padding(0, 4, 0, 4),
        };

        private static CheckBox Sub(string t, bool recuo = true) => new()
        {
            Text = t, AutoSize = true, Font = new Font("Segoe UI", 9f),
            Margin = new Padding(recuo ? 22 : 0, 2, 0, 2),
        };

        private static Button Perfil(string t, Action acao)
        {
            var b = new Button
            {
                Text = t, AutoSize = true, Height = 28, FlatStyle = FlatStyle.Flat,
                BackColor = Color.White, Cursor = Cursors.Hand, Margin = new Padding(0, 0, 8, 0),
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(180, 180, 180);
            b.Click += (_, _) => acao();
            return b;
        }

        private static Label Titulo(string t) => new()
        {
            Text = t, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 80, 160), AutoSize = true, Margin = new Padding(0, 6, 0, 4),
        };

        private static Label Dica(string t) => new()
        {
            Text = t, AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(0, 0, 0, 6),
        };

        private static Label Separador() => new()
        {
            Width = 600, Height = 1, BackColor = Color.FromArgb(210, 210, 210), Margin = new Padding(0, 10, 0, 8),
        };
    }
}
