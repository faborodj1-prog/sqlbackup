using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.IO;
using System.Text;

namespace SqlBackupConfig
{
    public class TabTeste : UserControl
    {
        private RichTextBox rtbLog       = new();
        private Button      btnExecutar  = new();
        private Button      btnLimpar    = new();
        private Label       lblStatus    = new();
        private ProgressBar progress     = new();

        private CancellationTokenSource? _cts;

        public TabTeste()
        {
            Dock = DockStyle.Fill;
            BuildLayout();
        }

        private void BuildLayout()
        {
            // ── Topo: info + botões ──────────────────────────────────
            var topo = new Panel
            {
                Dock      = DockStyle.Top,
                Height    = 132,
                Padding   = new Padding(12, 10, 12, 8),
                BackColor = Color.FromArgb(245, 247, 252),
            };

            var titulo = new Label
            {
                Text      = "🧪  Teste da Rotina de Backup",
                Font      = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 80, 160),
                AutoSize  = true,
                Location  = new Point(12, 10),
            };

            var dica = new Label
            {
                Text      = "Executa a rotina completa usando o appsettings.json atual. Salve as configurações antes de testar.",
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = Color.DimGray,
                AutoSize  = true,
                Location  = new Point(12, 34),
            };

            // Aviso permanente: esta execução não conta como agendamento
            var painelAviso = new Panel
            {
                Width     = 560,
                Height    = 28,
                BackColor = Color.FromArgb(255, 244, 206),
                Location  = new Point(12, 56),
            };
            painelAviso.Controls.Add(new Label
            {
                Text      = "⚠  Esta execução é apenas para teste — não substitui o agendamento em produção.",
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(120, 80, 0),
                AutoSize  = true,
                Location  = new Point(8, 6),
            });

            btnExecutar = new Button
            {
                Text      = "▶  Executar Backup Agora",
                Width     = 200,
                Height    = 34,
                BackColor = Color.FromArgb(16, 124, 16),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Location  = new Point(12, 90),
            };
            btnExecutar.FlatAppearance.BorderSize = 0;
            btnExecutar.Click += BtnExecutar_Click;

            btnLimpar = new Button
            {
                Text      = "🗑  Limpar Log",
                Width     = 120,
                Height    = 34,
                BackColor = Color.FromArgb(200, 200, 200),
                ForeColor = Color.Black,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                Location  = new Point(220, 90),
            };
            btnLimpar.FlatAppearance.BorderSize = 0;
            btnLimpar.Click += (_, _) => rtbLog.Clear();

            topo.Controls.AddRange(new Control[] { titulo, dica, painelAviso, btnExecutar, btnLimpar });

            // ── Barra de status ──────────────────────────────────────
            var barraStatus = new Panel
            {
                Dock      = DockStyle.Top,
                Height    = 28,
                BackColor = Color.FromArgb(235, 235, 235),
                Padding   = new Padding(8, 4, 8, 4),
            };

            lblStatus = new Label
            {
                Text      = "Aguardando...",
                AutoSize  = true,
                Font      = new Font("Segoe UI", 8.5f),
                ForeColor = Color.DimGray,
                Location  = new Point(8, 6),
            };

            progress = new ProgressBar
            {
                Style   = ProgressBarStyle.Marquee,
                Height  = 6,
                Dock    = DockStyle.Bottom,
                Visible = false,
            };

            barraStatus.Controls.Add(lblStatus);
            barraStatus.Controls.Add(progress);

            // ── Área de log ──────────────────────────────────────────
            rtbLog = new RichTextBox
            {
                Dock        = DockStyle.Fill,
                BackColor   = Color.FromArgb(18, 18, 18),
                ForeColor   = Color.FromArgb(204, 204, 204),
                Font        = new Font("Consolas", 9f),
                ReadOnly    = true,
                BorderStyle = BorderStyle.None,
                ScrollBars  = RichTextBoxScrollBars.Vertical,
                WordWrap    = true,
            };

            // Ordem de adição (Bottom para Top, Fill por último)
            Controls.Add(rtbLog);
            Controls.Add(barraStatus);
            Controls.Add(topo);
        }

        // ── Executar backup ──────────────────────────────────────────
        private void BtnExecutar_Click(object? s, EventArgs e)
        {
            // Carrega config atual do appsettings.json
            var settings = ConfigService.Carregar();
            var cfg      = settings.Backup;

            if (string.IsNullOrWhiteSpace(cfg.DbName) || string.IsNullOrWhiteSpace(cfg.Instance))
            {
                MessageBox.Show("Configure o banco de dados antes de testar.",
                    "Configuração incompleta", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // UI: bloqueia botão, mostra progresso
            btnExecutar.Enabled = false;
            btnExecutar.Text    = "⏳  Executando...";
            progress.Visible    = true;
            SetStatus("⏳ Rotina em execução...", Color.FromArgb(0, 100, 180));

            AppendLog($"{'═',60}", Color.FromArgb(80, 80, 80));
            AppendLog($"  INÍCIO — {DateTime.Now:dd/MM/yyyy HH:mm:ss}", Color.FromArgb(100, 180, 255));
            AppendLog($"  Banco: {cfg.DbName}  |  Instância: {cfg.Instance}", Color.FromArgb(160, 160, 160));
            AppendLog($"{'═',60}", Color.FromArgb(80, 80, 80));

            _cts = new CancellationTokenSource();

            Task.Run(() =>
            {
                // Redireciona o Logger para o RichTextBox
                LoggerProxy.OnLog = (msg, tipo) => Invoke(() => AppendLogDoEngine(msg, tipo));

                try
                {
                    // Monta BackupConfig a partir das configurações do painel
                    var backupCfg = new BackupConfigProxy
                    {
                        DbName              = cfg.DbName,
                        Instance            = cfg.Instance,
                        Porta               = cfg.Porta,
                        Usuario             = cfg.Usuario,
                        Senha               = cfg.Senha,
                        PastaBase           = cfg.PastaBase,
                        DiasIncremental     = cfg.DiasIncremental,
                        IntervalHoras       = cfg.IntervalHoras,
                        DiasFull            = cfg.DiasFull,
                        HoraFull            = cfg.HoraFull,
                        DiaSemanaDbcc       = cfg.DiaSemanaDbcc,
                        HoraDbcc            = cfg.HoraDbcc,
                        HoraInicioCiclo = cfg.HoraInicioCiclo,
                        MaxDiasAnteriores   = cfg.MaxDiasAnteriores,
                        MaxDiasZip          = cfg.MaxDiasZip,
                        MaxDiasRecente      = cfg.MaxDiasRecente,
                        MaxDiasBusca        = cfg.MaxDiasBusca,
                        MaxCopias           = cfg.MaxCopias,
                        TaskName            = cfg.TaskName,
                        DiaSemanaIndices     = cfg.DiaSemanaIndices,
                        HoraIndices          = cfg.HoraIndices,
                        ThresholdFragmentacao = cfg.ThresholdFragmentacao,
                        ThresholdRebuild      = cfg.ThresholdRebuild,
                        ModoExecucao          = cfg.ModoExecucao,
                    };

                    var engine = new BackupEngineProxy(backupCfg);
                    engine.Executar();

                    Invoke(() =>
                    {
                        AppendLog($"{'═',60}", Color.FromArgb(80, 80, 80));
                        AppendLog($"  ✔  ROTINA CONCLUÍDA — {DateTime.Now:HH:mm:ss}", Color.FromArgb(80, 220, 80));
                        AppendLog($"{'═',60}", Color.FromArgb(80, 80, 80));
                        SetStatus("✔ Concluído com sucesso", Color.FromArgb(0, 140, 0));
                    });
                }
                catch (Exception ex)
                {
                    Invoke(() =>
                    {
                        AppendLog($"  ✘  ERRO: {ex.Message}", Color.FromArgb(255, 80, 80));
                        AppendLog(ex.StackTrace ?? "", Color.FromArgb(180, 60, 60));
                        SetStatus("✘ Erro durante a execução", Color.FromArgb(180, 0, 0));
                    });
                }
                finally
                {
                    LoggerProxy.OnLog = null;
                    Invoke(() =>
                    {
                        btnExecutar.Enabled = true;
                        btnExecutar.Text    = "▶  Executar Backup Agora";
                        progress.Visible    = false;
                    });
                }
            }, _cts.Token);
        }

        // ── Helpers de log ───────────────────────────────────────────
        private void AppendLogDoEngine(string msg, string tipo)
        {
            var cor = tipo switch
            {
                "OK"    => Color.FromArgb(80, 220, 80),
                "WARN"  => Color.FromArgb(255, 200, 60),
                "ERROR" => Color.FromArgb(255, 80, 80),
                "ALERT" => Color.FromArgb(255, 140, 40),
                "SEP"   => Color.FromArgb(70, 70, 70),
                _       => Color.FromArgb(200, 200, 200),
            };
            AppendLog(msg, cor);
        }

        private void AppendLog(string texto, Color cor)
        {
            rtbLog.SelectionStart  = rtbLog.TextLength;
            rtbLog.SelectionLength = 0;
            rtbLog.SelectionColor  = cor;
            rtbLog.AppendText($"{texto}{Environment.NewLine}");
            rtbLog.SelectionColor  = rtbLog.ForeColor;
            rtbLog.ScrollToCaret();
        }

        private void SetStatus(string msg, Color cor)
        {
            lblStatus.Text      = msg;
            lblStatus.ForeColor = cor;
        }
    }

    // ── Proxy estático para redirecionar o Logger ────────────────────
    public static class LoggerProxy
    {
        public static Action<string, string>? OnLog { get; set; }

        public static void Escrever(string msg, string tipo) =>
            OnLog?.Invoke(msg, tipo);
    }
}
