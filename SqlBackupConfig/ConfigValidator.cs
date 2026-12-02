using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SqlBackupConfig
{
    // ================================================================
    // VALIDADOR INTELIGENTE DE CONFIGURAÇÃO — v1
    //
    // Centraliza todas as regras de validação, sugestão e bloqueio.
    // Chamado antes de salvar o appsettings.json.
    //
    // Três níveis de resultado:
    //   BLOQUEIO  → impede salvar, exige correção
    //   ALERTA    → avisa mas permite salvar (usuário confirma)
    //   SUGESTÃO  → dica informativa, sem impacto no salvamento
    //
    // Regras implementadas:
    //   R01 — FULL não pode ser no mesmo dia que DBCC
    //   R02 — FULL não pode ser no mesmo dia que Índices
    //   R03 — DBCC e Índices no mesmo dia precisam de intervalo mínimo
    //   R04 — HoraFull não pode conflitar com HoraDbcc (±2h)
    //   R05 — Múltiplos dias de FULL desperdiçam disco e aumentam risco
    //   R06 — IntervalHoras incompatível com janelas de manutenção
    //   R07 — MaxCopias insuficiente para o ciclo configurado
    //   R08 — ThresholdModificadoPercent pode causar falso positivo
    //   R09 — JanelaFull ausente para banco em FULL Recovery
    //   R10 — REMOVIDO (HoraInicioCiclo era obsoleto — campo já eliminado da UI)
    // ================================================================

    public enum Severidade { Bloqueio, Alerta, Sugestao }

    public class ItemValidacao
    {
        public Severidade Severidade { get; init; }
        public string     Codigo     { get; init; } = "";
        public string     Titulo     { get; init; } = "";
        public string     Detalhe    { get; init; } = "";
        public string?    Sugestao   { get; init; }
    }

    public class ResultadoValidacao
    {
        public List<ItemValidacao> Itens { get; } = new();
        public bool TemBloqueio  => Itens.Any(i => i.Severidade == Severidade.Bloqueio);
        public bool TemAlerta    => Itens.Any(i => i.Severidade == Severidade.Alerta);
        public bool TemSugestao  => Itens.Any(i => i.Severidade == Severidade.Sugestao);
    }

    public static class ConfigValidator
    {
        // ── Ponto de entrada ─────────────────────────────────────────
        public static ResultadoValidacao Validar(BackupSection cfg)
        {
            var r = new ResultadoValidacao();

            R01_FullNoDiaDoDbcc(cfg, r);
            R02_FullNoDiaDeIndices(cfg, r);
            R03_DbccEIndicesMesmaJanela(cfg, r);
            R04_HoraFullConflitaDbcc(cfg, r);
            R05_MultiplosDiasFull(cfg, r);
            R06_IntervaloConflitaManutencao(cfg, r);
            R07_MaxCopiasInsuficiente(cfg, r);
            R08_ThresholdModificadoFalsoPositivo(cfg, r);
            R09_JanelaFullAusente(cfg, r);

            return r;
        }

        // ── Exibe o resultado em dialog e retorna se pode salvar ─────
        // Retorna true = pode salvar, false = bloqueado pelo usuário ou por erro


        // ════════════════════════════════════════════════════════════
        // REGRAS
        // ════════════════════════════════════════════════════════════

        // R01 — FULL no mesmo dia que DBCC
        static void R01_FullNoDiaDoDbcc(BackupSection cfg, ResultadoValidacao r)
        {
            if (cfg.DiasFull == null || string.IsNullOrWhiteSpace(cfg.DiaSemanaDbcc)) return;
            if (!cfg.DiasFull.Contains(cfg.DiaSemanaDbcc, StringComparer.OrdinalIgnoreCase)) return;

            r.Itens.Add(new ItemValidacao
            {
                Severidade = Severidade.Bloqueio,
                Codigo     = "R01",
                Titulo     = "FULL e DBCC no mesmo dia",
                Detalhe    = $"O dia '{cfg.DiaSemanaDbcc}' está em DiasFull e também é o dia do DBCC CHECKDB. " +
                             "O DBCC é uma operação pesada de leitura — rodando junto com o FULL (que lê o banco inteiro) " +
                             "pode dobrar o tempo de I/O e travar o servidor.",
                Sugestao   = $"Remova '{cfg.DiaSemanaDbcc}' dos DiasFull ou mude o DiaSemanaDbcc para outro dia.",
            });
        }

        // R02 — FULL no mesmo dia que Índices
        static void R02_FullNoDiaDeIndices(BackupSection cfg, ResultadoValidacao r)
        {
            if (cfg.DiasFull == null || string.IsNullOrWhiteSpace(cfg.DiaSemanaIndices)) return;
            if (!cfg.DiasFull.Contains(cfg.DiaSemanaIndices, StringComparer.OrdinalIgnoreCase)) return;

            r.Itens.Add(new ItemValidacao
            {
                Severidade = Severidade.Alerta,
                Codigo     = "R02",
                Titulo     = "FULL e Reorganização de Índices no mesmo dia",
                Detalhe    = $"O dia '{cfg.DiaSemanaIndices}' está em DiasFull e também é o dia dos Índices. " +
                             "REBUILD de índices bloqueia tabelas (Express/Standard). Se o FULL rodar próximo ao horário dos Índices, " +
                             "o banco fica com I/O máximo por tempo prolongado.",
                Sugestao   = $"Mova a Reorganização de Índices para outro dia — preferencialmente o dia seguinte ao FULL.",
            });
        }

        // R03 — DBCC e Índices no mesmo dia com menos de 3h de intervalo
        static void R03_DbccEIndicesMesmaJanela(BackupSection cfg, ResultadoValidacao r)
        {
            if (string.IsNullOrWhiteSpace(cfg.DiaSemanaDbcc) || string.IsNullOrWhiteSpace(cfg.DiaSemanaIndices)) return;
            if (!cfg.DiaSemanaDbcc.Equals(cfg.DiaSemanaIndices, StringComparison.OrdinalIgnoreCase)) return;

            var horaDbcc    = ParseHora(cfg.HoraDbcc);
            var horaIndices = ParseHora(cfg.HoraIndices);
            if (horaDbcc == null || horaIndices == null) return;

            var diff = (horaIndices.Value - horaDbcc.Value).TotalHours;
            // Considera que Índices podem ser no dia seguinte (ex: DBCC 23h, Índices 02h)
            if (diff < 0) diff += 24;

            if (diff < 3)
            {
                r.Itens.Add(new ItemValidacao
                {
                    Severidade = Severidade.Alerta,
                    Codigo     = "R03",
                    Titulo     = "DBCC e Índices com intervalo menor que 3h",
                    Detalhe    = $"DBCC às {cfg.HoraDbcc} e Índices às {cfg.HoraIndices} no mesmo dia ({cfg.DiaSemanaDbcc}). " +
                                 $"Intervalo de apenas {diff:F0}h. Para bancos grandes, o DBCC pode ainda estar rodando " +
                                 "quando os Índices iniciarem.",
                    Sugestao   = $"Aumente o intervalo para pelo menos 3h — ex: DBCC às 22:00 e Índices às 02:00 do dia seguinte.",
                });
            }
        }

        // R04 — HoraFull conflita com HoraDbcc (±2h no mesmo dia)
        static void R04_HoraFullConflitaDbcc(BackupSection cfg, ResultadoValidacao r)
        {
            if (cfg.DiasFull == null || string.IsNullOrWhiteSpace(cfg.DiaSemanaDbcc)) return;
            if (!cfg.DiasFull.Contains(cfg.DiaSemanaDbcc, StringComparer.OrdinalIgnoreCase)) return;

            var horaFull = ParseHora(cfg.HoraFull);
            var horaDbcc = ParseHora(cfg.HoraDbcc);
            if (horaFull == null || horaDbcc == null) return;

            var diff = Math.Abs((horaFull.Value - horaDbcc.Value).TotalHours);
            if (diff > 12) diff = 24 - diff;

            if (diff < 2)
            {
                r.Itens.Add(new ItemValidacao
                {
                    Severidade = Severidade.Alerta,
                    Codigo     = "R04",
                    Titulo     = "HoraFull e HoraDbcc muito próximos",
                    Detalhe    = $"FULL às {cfg.HoraFull} e DBCC às {cfg.HoraDbcc} com diferença de apenas {diff:F0}h. " +
                                 "O FULL leva vários minutos e o DBCC horas — podem se sobrepor.",
                    Sugestao   = "Mantenha pelo menos 3h de distância entre HoraFull e HoraDbcc.",
                });
            }
        }

        // R05 — Múltiplos dias de FULL
        static void R05_MultiplosDiasFull(BackupSection cfg, ResultadoValidacao r)
        {
            if (cfg.DiasFull == null || cfg.DiasFull.Count <= 1) return;

            r.Itens.Add(new ItemValidacao
            {
                Severidade = Severidade.Alerta,
                Codigo     = "R05",
                Titulo     = $"Múltiplos dias de FULL ({cfg.DiasFull.Count}x/semana)",
                Detalhe    = $"DiasFull configurado com {cfg.DiasFull.Count} dias: {string.Join(", ", cfg.DiasFull)}. " +
                             "Cada FULL copia o banco inteiro — múltiplos FULLs por semana " +
                             "criam ciclos curtos, aumentam o uso de disco e elevam o risco de " +
                             "FULL em horário de produção. Além disso, MaxCopias se aplica por ciclo, " +
                             "então a retenção efetiva fica muito menor que o esperado.",
                Sugestao   = "Para bancos em FULL Recovery: 1 FULL/semana + LOG de transação nos outros dias. " +
                             "Para bancos em SIMPLE: 1-2 FULLs/semana + Diferencial nos outros dias.",
            });
        }

        // R06 — IntervalHoras incompatível com janelas de manutenção
        static void R06_IntervaloConflitaManutencao(BackupSection cfg, ResultadoValidacao r)
        {
            if (cfg.IntervalHoras <= 0) return;

            // Verifica se algum horário de manutenção cai exatamente em múltiplo do intervalo
            var horasManutencao = new List<(string nome, string? hora)>
            {
                ("DBCC",    cfg.HoraDbcc),
                ("Índices", cfg.HoraIndices),
                ("FULL",    cfg.HoraFull),
            };

            foreach (var (nome, horaStr) in horasManutencao)
            {
                var h = ParseHora(horaStr);
                if (h == null) continue;
                var minutos = h.Value.TotalMinutes;
                var intervMinutos = cfg.IntervalHoras * 60;
                // Verifica se o horário de manutenção cai exatamente num ciclo
                if (Math.Abs(minutos % intervMinutos) < 10 || Math.Abs(minutos % intervMinutos - intervMinutos) < 10)
                {
                    // Só alerta se for DBCC ou Índices (não FULL, que é intencional)
                    if (nome != "FULL")
                    {
                        r.Itens.Add(new ItemValidacao
                        {
                            Severidade = Severidade.Sugestao,
                            Codigo     = "R06",
                            Titulo     = $"{nome} coincide com ciclo de {cfg.IntervalHoras}h",
                            Detalhe    = $"Hora{nome} ({horaStr}) cai exatamente num múltiplo do IntervalHoras ({cfg.IntervalHoras}h). " +
                                         "O backup e a manutenção iniciarão simultaneamente.",
                            Sugestao   = $"Ajuste Hora{nome} em 30min para evitar sobreposição — ex: {h.Value.Add(TimeSpan.FromMinutes(30)):hh\\:mm}.",
                        });
                    }
                }
            }
        }

        // R07 — MaxCopias insuficiente para o ciclo
        static void R07_MaxCopiasInsuficiente(BackupSection cfg, ResultadoValidacao r)
        {
            if (cfg.DiasFull == null || cfg.MaxCopias <= 0) return;

            // Ciclo médio em dias = 7 / quantidade de dias de FULL
            var diasPorCiclo = cfg.DiasFull.Count > 0 ? 7.0 / cfg.DiasFull.Count : 7.0;
            var retencaoDias = (int)(diasPorCiclo * cfg.MaxCopias);

            if (retencaoDias < 14)
            {
                r.Itens.Add(new ItemValidacao
                {
                    Severidade = Severidade.Sugestao,
                    Codigo     = "R07",
                    Titulo     = $"Retenção efetiva de apenas ~{retencaoDias} dias",
                    Detalhe    = $"Com {cfg.DiasFull.Count} FULL(s)/semana e MaxCopias={cfg.MaxCopias}, " +
                                 $"o sistema mantém aproximadamente {retencaoDias} dias de histórico. " +
                                 "Para produção, recomenda-se pelo menos 14-21 dias.",
                    Sugestao   = cfg.DiasFull.Count > 1
                        ? $"Reduza DiasFull para 1 dia/semana (retenção sobe para ~{cfg.MaxCopias * 7} dias) " +
                          $"ou aumente MaxCopias para {(int)Math.Ceiling(14.0 / diasPorCiclo) + 1}."
                        : $"Aumente MaxCopias para {(int)Math.Ceiling(14.0 / diasPorCiclo) + 1} para garantir 14+ dias.",
                });
            }
        }

        // R08 — ThresholdModificadoPercent pode causar falso positivo
        static void R08_ThresholdModificadoFalsoPositivo(BackupSection cfg, ResultadoValidacao r)
        {
            if (cfg.ThresholdModificadoPercent is > 0 and < 70)
            {
                r.Itens.Add(new ItemValidacao
                {
                    Severidade = Severidade.Sugestao,
                    Codigo     = "R08",
                    Titulo     = $"ThresholdModificadoPercent = {cfg.ThresholdModificadoPercent}% pode gerar falso positivo",
                    Detalhe    = "Valores abaixo de 70% podem ser atingidos naturalmente pelo bitmap diferencial do SQL Server " +
                                 "mesmo sem escrita real intensa — especialmente após reinício do serviço ou checkpoint. " +
                                 "Isso pode disparar alertas desnecessários.",
                    Sugestao   = "Use 0 para desativar a avaliação por escrita (recomendado) ou aumente para 80-90%.",
                });
            }
        }

        // R09 — JanelaFull ausente
        static void R09_JanelaFullAusente(BackupSection cfg, ResultadoValidacao r)
        {
            if (string.IsNullOrWhiteSpace(cfg.JanelaFullInicio) || string.IsNullOrWhiteSpace(cfg.JanelaFullFim))
            {
                r.Itens.Add(new ItemValidacao
                {
                    Severidade = Severidade.Sugestao,
                    Codigo     = "R09",
                    Titulo     = "JanelaFullInicio/Fim não configurado",
                    Detalhe    = "Sem janela configurada, FULL de emergência (ex: cadeia de LOG quebrada) " +
                                 "pode ocorrer a qualquer hora — inclusive em horário de produção.",
                    Sugestao   = "Configure JanelaFullInicio: \"00:00\" e JanelaFullFim: \"05:00\" para restringir " +
                                 "FULL emergencial à madrugada.",
                });
            }
        }

        // ── Helpers ──────────────────────────────────────────────────
        static TimeSpan? ParseHora(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            return TimeSpan.TryParse(s, out var t) ? t : null;
        }
    }

    // ================================================================
    // FORM DE VALIDAÇÃO — clique no alerta para ir ao campo problemático
    // ================================================================

    // Mapeamento de regra → aba e campo no FormConfig
    public record NavInfo(string NomeAba, string NomeCampo, string Instrucao);

    public class FormValidacao : Form
    {
        private readonly ResultadoValidacao _resultado;
        private readonly Action<string, string> _navegarPara; // (nomeAba, nomeCampo)
        public bool DeveNavegar { get; private set; } = false;

        public FormValidacao(ResultadoValidacao resultado, Action<string, string> navegarPara)
        {
            _resultado   = resultado;
            _navegarPara = navegarPara;
            Text            = "Validação da Configuração";
            Size            = new Size(700, 540);
            MinimumSize     = new Size(620, 420);
            StartPosition   = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            BackColor       = Color.FromArgb(30, 30, 30);
            ForeColor       = Color.FromArgb(220, 220, 220);
            Font            = new Font("Segoe UI", 9f);
            BuildLayout();
        }

        private static readonly Dictionary<string, NavInfo> _nav = new()
        {
            ["R01"] = new("📅  Agendamento",    "DiasFull",                 "Remova o dia do DBCC dos DiasFull"),
            ["R02"] = new("📅  Agendamento",    "DiasFull",                 "Remova o dia dos Índices dos DiasFull"),
            ["R03"] = new("🔧  Manutenção",     "HoraDbcc",                 "Aumente o intervalo entre HoraDbcc e HoraIndices"),
            ["R04"] = new("📅  Agendamento",    "HoraFull",                 "Aumente o intervalo entre HoraFull e HoraDbcc"),
            ["R05"] = new("📅  Agendamento",    "DiasFull",                 "Reduza DiasFull para apenas 1 dia por semana"),
            ["R06"] = new("🔧  Manutenção",     "HoraDbcc",                 "Ajuste HoraDbcc ou HoraIndices em +30min"),
            ["R07"] = new("📁  Pastas & Retenção","MaxCopias",              "Aumente o MaxCopias para garantir mais dias de histórico"),
            ["R08"] = new("🔧  Manutenção",     "ThresholdModificado",      "Defina 0 para desativar ou aumente para 80%+"),
            ["R09"] = new("📅  Agendamento",    "JanelaFull",               "Configure JanelaFullInicio e JanelaFullFim"),
        };

        private void BuildLayout()
        {
            var temBloqueio = _resultado.TemBloqueio;

            // Cabeçalho
            var header = new Panel { Dock = DockStyle.Top, Height = 52, BackColor = Color.FromArgb(20, 20, 20), Padding = new Padding(16, 0, 16, 0) };
            var lblTit = new Label
            {
                Text      = temBloqueio
                    ? "⛔  Configuração inválida — corrija os erros antes de salvar"
                    : "⚠   Clique em um alerta para ir direto ao campo e corrigir",
                ForeColor = temBloqueio ? Color.FromArgb(239, 68, 68) : Color.FromArgb(245, 158, 11),
                Font      = new Font("Segoe UI", 10f, FontStyle.Bold),
                Dock      = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            header.Controls.Add(lblTit);

            // Lista de itens
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(10, 6, 10, 6) };
            var flow   = new FlowLayoutPanel
            {
                Dock          = DockStyle.Top,
                FlowDirection = FlowDirection.TopDown,
                WrapContents  = false,
                AutoSize      = true,
                Width         = 660,
            };

            foreach (var item in _resultado.Itens.OrderBy(i => i.Severidade))
                flow.Controls.Add(CriarCard(item));

            scroll.Controls.Add(flow);

            // Rodapé
            var footer = new Panel { Dock = DockStyle.Bottom, Height = 50, BackColor = Color.FromArgb(20, 20, 20), Padding = new Padding(12, 8, 12, 8) };
            var btnFlow = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };

            if (!temBloqueio)
            {
                var btnSalvar = CriarBotao("✔  Salvar assim mesmo", Color.FromArgb(70, 70, 70));
                btnSalvar.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
                btnFlow.Controls.Add(btnSalvar);
            }

            var btnCancelar = CriarBotao(temBloqueio ? "✖  Voltar e corrigir" : "✖  Cancelar", Color.FromArgb(90, 90, 90));
            btnCancelar.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            btnFlow.Controls.Add(btnCancelar);
            footer.Controls.Add(btnFlow);

            Controls.Add(scroll);
            Controls.Add(header);
            Controls.Add(footer);
        }

        private Panel CriarCard(ItemValidacao item)
        {
            var (corBorda, corTitulo, icone) = item.Severidade switch
            {
                Severidade.Bloqueio => (Color.FromArgb(239, 68, 68),  Color.FromArgb(239, 68, 68),  "⛔"),
                Severidade.Alerta   => (Color.FromArgb(245, 158, 11), Color.FromArgb(245, 158, 11), "⚠ "),
                _                   => (Color.FromArgb(99, 102, 241),  Color.FromArgb(147, 150, 255),"💡"),
            };

            var temNav = _nav.ContainsKey(item.Codigo);
            var card   = new Panel
            {
                Width     = 648,
                AutoSize  = true,
                BackColor = Color.FromArgb(42, 42, 42),
                Margin    = new Padding(0, 0, 0, 8),
                Cursor    = temNav ? Cursors.Hand : Cursors.Default,
            };

            if (temNav)
            {
                card.MouseEnter += (s, e) => card.BackColor = Color.FromArgb(55, 55, 55);
                card.MouseLeave += (s, e) => card.BackColor = Color.FromArgb(42, 42, 42);
                card.Click      += (s, e) => NavAba(item.Codigo);
            }

            var borda = new Panel { Width = 3, Dock = DockStyle.Left, BackColor = corBorda };
            borda.Click += (s, e) => { if (temNav) NavAba(item.Codigo); };
            card.Controls.Add(borda);

            var inner = new FlowLayoutPanel
            {
                Dock          = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents  = false,
                AutoSize      = true,
                Padding       = new Padding(10, 8, 10, 10),
            };
            // propagar clique nos filhos
            void PropClick(Control c) {
                if (temNav) { c.Cursor = Cursors.Hand; c.Click += (s, e) => NavAba(item.Codigo); }
                foreach (Control ch in c.Controls) PropClick(ch);
            }

            // Título
            var lblTit = new Label
            {
                Text      = $"{icone}  [{item.Codigo}] {item.Titulo}",
                ForeColor = corTitulo,
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                AutoSize  = true,
                Margin    = new Padding(0, 0, 0, 3),
            };
            inner.Controls.Add(lblTit);

            // Detalhe
            var lblDet = new Label
            {
                Text        = item.Detalhe,
                ForeColor   = Color.FromArgb(175, 175, 175),
                Font        = new Font("Segoe UI", 8.5f),
                AutoSize    = true,
                MaximumSize = new Size(610, 0),
                Margin      = new Padding(0, 0, 0, 4),
            };
            inner.Controls.Add(lblDet);

            // Sugestão
            if (!string.IsNullOrWhiteSpace(item.Sugestao))
                inner.Controls.Add(new Label
                {
                    Text        = "→ " + item.Sugestao,
                    ForeColor   = Color.FromArgb(99, 200, 150),
                    Font        = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                    AutoSize    = true,
                    MaximumSize = new Size(610, 0),
                    Margin      = new Padding(0, 0, 0, 6),
                });

            // Botão "Ir ao campo" se tiver navegação
            if (temNav)
            {
                var nav = _nav[item.Codigo];
                var btnIr = new Button
                {
                    Text      = $"🔗  Ir para: {nav.NomeAba}  →  {nav.NomeCampo}",
                    AutoSize  = true,
                    BackColor = Color.FromArgb(239, 68, 68, 30),
                    ForeColor = corTitulo,
                    FlatStyle = FlatStyle.Flat,
                    Font      = new Font("Segoe UI", 8f, FontStyle.Bold),
                    Height    = 24,
                    Margin    = new Padding(0, 0, 0, 0),
                    Cursor    = Cursors.Hand,
                };
                btnIr.FlatAppearance.BorderColor = corBorda;
                btnIr.FlatAppearance.BorderSize  = 1;
                btnIr.Click += (s, e) => NavAba(item.Codigo);
                inner.Controls.Add(btnIr);
            }

            card.Controls.Add(inner);
            PropClick(inner);
            return card;
        }

        private void NavAba(string codigo)
        {
            if (!_nav.TryGetValue(codigo, out var nav)) return;
            DeveNavegar = true;
            DialogResult = DialogResult.Cancel;
            // Fecha o form primeiro, depois navega para o campo ficar visível
            // BeginInvoke garante que o Close() termina antes da navegação
            var nomeAba   = nav.NomeAba;
            var nomeCampo = nav.NomeCampo;
            FormClosed += (s, e) => _navegarPara(nomeAba, nomeCampo);
            Close();
        }

        private static Button CriarBotao(string texto, Color cor)
        {
            var btn = new Button
            {
                Text      = texto,
                AutoSize  = true,
                BackColor = cor,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font      = new Font("Segoe UI", 9f, FontStyle.Bold),
                Height    = 32,
                Padding   = new Padding(12, 0, 12, 0),
                Margin    = new Padding(6, 0, 0, 0),
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }
    }
}
