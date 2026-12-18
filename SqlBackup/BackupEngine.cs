namespace SqlBackup
{
    /// <summary>
    /// Motor de backup — espelha a lógica do backup-food.bat.
    ///
    /// ESTRUTURA DE PASTAS (igual ao bat):
    ///   PastaBase\
    ///     ciclo_DDMMYYYY\             ← pasta do ciclo ativo (DDMMYYYY = data do FULL que iniciou o ciclo)
    ///       food_full_DDMMYYYY.bak
    ///       food_inc_DDMMYYHHmm.bak
    ///       food_final_DDMMYYHHmm.bak ← diferencial final antes de compactar
    ///       rotinaquebrada.txt         ← marcador quando FULL externo foi detectado
    ///     zip\
    ///       DDMMYYYY.zip              ← ciclo compactado (normal)
    ///       quebra_DDMMYYYY.zip       ← ciclo compactado por quebra externa
    ///     backup_salvo\               ← cópias em caso de corrupção
    ///
    /// LÓGICA DO DIA LÓGICO (v20 — ciclo baseado no FULL):
    ///   O dia lógico NÃO usa mais HoraInicioCiclo como corte fixo.
    ///   Em vez disso, o ciclo começa EXATAMENTE quando um FULL é executado
    ///   (DiasFull + HoraFull) e dura até que o próximo FULL seja executado.
    ///
    ///   Exemplo — FULL: Segunda, Quarta, Sexta às 09:00
    ///     Segunda  08:59 → ciclo ainda é da Sexta anterior
    ///     Segunda  09:00 → início do novo ciclo (FULL) → ciclo da Segunda
    ///     Terça    qualquer hora → ciclo da Segunda (incremental)
    ///     Quarta   08:59 → ciclo da Segunda (incremental)
    ///     Quarta   09:00 → fecha ciclo da Segunda + início ciclo da Quarta (FULL)
    ///
    /// QUEBRA DE CICLO (backup externo):
    ///   Única forma de interromper o ciclo antes do próximo FULL planejado.
    ///   Detectada quando o msdb registra um FULL mais recente que o arquivo local.
    ///   O ciclo atual é compactado como quebra_DDMMYYYY.zip e recomeça.
    /// </summary>
    public class BackupEngine
    {
        private readonly BackupConfig          _cfg;
        private readonly SqlServerCapabilities _caps;
        private readonly SqlHelper             _sql;
        private readonly StatusWriter          _status;
        private TelegramClient?        _telegram;
        private MonitorClient?         _monitor;
        private string _hoje      = "";
        private string _diaSemana = "";
        private string _estrategia = "Simple"; // "Simple" | "Full"
        private ResumoBackup _resumo = ResumoBackup.Ok("Nenhuma operação realizada");

        // Throttle: envia a sugestão de reversão FULL→SIMPLE no máximo 1× por dia.
        // Implementado via arquivo em disco porque o motor é um processo novo a cada
        // execução — o campo static seria resetado a DateTime.MinValue a cada invocação.
        private static readonly string _nomeMarkerReversao = ".alerta_reversao";

        private bool JaEnviouAlertaReversaoHoje()
        {
            try
            {
                var path = Path.Combine(_cfg.PastaBase, _nomeMarkerReversao);
                if (!File.Exists(path)) return false;
                return File.ReadAllText(path).Trim() == DateTime.Today.ToString("yyyy-MM-dd");
            }
            catch { return false; }
        }

        private void GravarAlertaReversaoHoje()
        {
            try { File.WriteAllText(Path.Combine(_cfg.PastaBase, _nomeMarkerReversao), DateTime.Today.ToString("yyyy-MM-dd")); }
            catch { }
        }

        public BackupEngine(BackupConfig cfg)
        {
            _cfg    = cfg;
            // Carrega (ou detecta e persiste) o perfil de capacidades do SQL Server.
            // Na primeira execução cria sqlserver_profile.json em PastaBase.
            // Atualizado automaticamente no primeiro dia de cada mês.
            _caps   = SqlVersionProfile.CarregarOuDetectar(cfg);
            _sql    = new SqlHelper(cfg, _caps);
            _status = new StatusWriter(cfg);
            // TelegramClient é instanciado após calcular _hoje (precisa do ciclo)
        }

        // ================================================================
        // ENTRY POINT
        // ================================================================
        public ResumoBackup Executar()
        {
            Logger.Sep();
            Logger.Info($"=== INÍCIO — Banco: {_cfg.DbName} ===");
            _status.Rodando();

            _hoje      = CalcularDiaLogico();
            _diaSemana = DiaSemanaAtual();
            Logger.Info($"Ciclo: {_hoje} ({_diaSemana}) | Hora: {DateTime.Now:HH:mm}");
            Logger.Info($"[Profile] SQL: {_caps.VersaoCompleta} | Edição: {_caps.Edicao} | " +
                        $"Compression={_caps.SupportsBackupCompression} " +
                        $"OnlineRebuild={_caps.SupportsOnlineRebuild} " +
                        $"IntelligentMemory={_caps.IntelligentMemory}");

            // Instancia o Telegram e Monitor agora que temos o ciclo
            _telegram = new TelegramClient(_cfg, _hoje);
            _monitor  = new MonitorClient(_cfg, _hoje);

            AplicarChavesDeFuncionalidade();

            // EnviarIniciado removido: o evento "Iniciado" chega ao monitor com
            // _estrategia ainda no valor padrão "Simple" (AvaliarEstrategia ainda
            // não rodou), o que cria uma linha "⚠️ Alerta / Simple / Diferencial"
            // falsa no histórico a cada execução. Apenas o resultado final importa.

            // Verifica espaço em disco ANTES de qualquer operação
            // Aborta se não houver espaço mínimo configurado
            if (_cfg.BackupAtivo && _cfg.VerificarEspacoAtivo && !VerificarEspacoDisco()) return _resumo;

            // Avalia e ajusta o Recovery Model antes de qualquer backup.
            // Com backup desativado só roda o ajuste de memória (manutenção) — sem tocar em pastas de ciclo.
            if (_cfg.BackupAtivo) AvaliarEstrategia();
            else
            {
                Logger.Info("[Chaves] Backup DESATIVADO neste servidor — nenhum backup será gerado.");
                try { AvaliarMemoria(); } catch (Exception exMem) { Logger.Warn($"[Memória] {exMem.Message}"); }
            }

            // DBCC apenas no dia/hora configurado
            if (_cfg.ManutencaoAtiva && DeveRodarDbcc())
            {
                var (dbccOk, resumoDbcc) = VerificarIntegridade();
                if (!dbccOk)
                {
                    RotinaCorrupcao();
                    // Define resumo de ERRO antes de notificar. Sem isso, _resumo ficaria
                    // em "Nenhuma operação realizada" (valor inicial), o Telegram e o Monitor
                    // nunca seriam chamados (early return antes do bloco de notificação
                    // no final de Executar()), e o operador não saberia da corrupção.
                    _resumo = ResumoBackup.Erro(
                        $"DBCC CHECKDB detectou corrupção em [{_cfg.DbName}] — backups copiados para backup_salvo");
                    _status.Erro(_resumo.Mensagem);
                    _telegram?.EnviarErro(_resumo.Mensagem, "CorrupcaoDetectada");
                    return _resumo;
                }
                // DBCC OK — notifica o monitor com o resumo detalhado (duração + opções),
                // não apenas a frase genérica "banco íntegro" — assim o painel expansível
                // do dashboard mostra o resultado real do check.
                _telegram?.EnviarOk(resumoDbcc, "DbccOk");
            }

            // Compacta o ciclo anterior (busca T-1 até T-MAX)
            if (_cfg.BackupAtivo && _cfg.CompactarCicloAtivo) CompactarDiaAnterior();
            else if (_cfg.BackupAtivo) Logger.Info("[Chaves] Compactação do ciclo DESATIVADA.");

            // Rotina do ciclo de hoje
            if (_cfg.BackupAtivo) BackupHoje();

            // Índices no dia/hora configurado
            if (_cfg.ManutencaoAtiva && DeveRodarIndices())
            {
                // ReorganizarIndices() agora retorna um resumo detalhado (índice por
                // índice, ação tomada e resultado) — o mesmo nível de informação que
                // antes só existia no log local — para exibir no painel expansível
                // do monitor. (RebuildAdiado é enviado dentro do método quando necessário.)
                var resumoIndices = ReorganizarIndices();
                _telegram?.EnviarOk(resumoIndices, "IndicesOk");
            }

            // Limpa ZIPs antigos — separado por pasta
            if (_cfg.LimpezaZipAtiva)
            {
                ZipHelper.LimparAntigos(_cfg.PastaZip,        _cfg.MaxDiasZip,    excluirQuebras: true);
                ZipHelper.LimparAntigos(_cfg.PastaZipQuebras, _cfg.MaxQuebrasZip);
            }
            else Logger.Info("[Chaves] Limpeza de ZIPs antigos DESATIVADA.");

            Logger.Sep();
            Logger.Ok("=== FIM DA ROTINA ===");

            // Backup desativado: não gera o evento genérico "nenhuma operação" no histórico do monitor
            // (manutenções já enviaram seus próprios eventos). Erros/alertas continuam sendo notificados.
            if (!_cfg.BackupAtivo && !_resumo.TemErro && !_resumo.TemAlerta)
            {
                _status.Ok("Backup desativado neste servidor (manutenção/sincronizações ativas conforme configuração).");
                return _resumo;
            }

            // Determina TipoOperacao pela mensagem do resumo.
            // "_final_" = diferencial de fechamento antes de compactar o ciclo.
            var tipoOp = _resumo.Mensagem.Contains("_log_")   ? "Log"
                       : _resumo.Mensagem.Contains("_inc_")   ? "Diferencial"
                       : _resumo.Mensagem.Contains("_full_")  ? "Full"
                       : _resumo.Mensagem.Contains("_final_") ? "Diferencial (âncora)"
                       : "Diferencial";
            _status.DefinirContexto(_estrategia, tipoOp);

            // Notificação via TelegramClient (posta em /api/backup com dados completos:
            // ClienteNome de TOTAL_CLIENTE_INFO, tamanhos reais, Recovery Model).
            // _monitor.Enviar*() NÃO é chamado aqui para evitar linha duplicada no
            // histórico com ClienteNome vazio e TamanhoDadosGB = 0 (limite do /evento).
            if (_resumo.TemErro)        { _status.Erro(_resumo.Mensagem);   _telegram?.EnviarErro(_resumo.Mensagem,   tipoOp); }
            else if (_resumo.TemAlerta) { _status.Alerta(_resumo.Mensagem); _telegram?.EnviarAlerta(_resumo.Mensagem, tipoOp); }
            else                        { _status.Ok(_resumo.Mensagem);     _telegram?.EnviarOk(_resumo.Mensagem,     tipoOp); }
            return _resumo;
        }

        // ================================================================
        // CHAVES DE FUNCIONALIDADE
        // Traduz as chaves Sim/Não para a semântica "0 = desativado" que o motor
        // já entende nos thresholds. Aplicado em memória, DEPOIS do ConfigSync —
        // não altera o appsettings.json.
        // ================================================================
        private void AplicarChavesDeFuncionalidade()
        {
            if (!_cfg.AlertasAtivo)
            {
                _cfg.ThresholdSimpleGB          = 0;
                _cfg.ThresholdModificadoPercent = 0;
                _cfg.AlertaEspacoLivreGB        = 0;
                _cfg.AlertaLogsCicloGB          = 0;
                Logger.Info("[Chaves] Alertas DESATIVADOS.");
            }
            if (!_cfg.ManutencaoAtiva || !_cfg.ShrinkLogAtivo) _cfg.ThresholdLogPercent    = 0;
            if (!_cfg.ManutencaoAtiva || !_cfg.MemoriaAtiva)   _cfg.ReservaMemoriaPercent  = 0;
            if (!_cfg.ManutencaoAtiva) Logger.Info("[Chaves] Manutenção DESATIVADA (DBCC, índices, shrink, memória).");
            if (!_cfg.VerificarBackupAtivo) Logger.Warn("[Chaves] Verificação de backup (VERIFYONLY) DESATIVADA.");
        }

        // ================================================================
        // DIA LÓGICO (v20)
        //
        // O ciclo começa no momento em que um FULL é executado:
        //   dia ∈ DiasFull  AND  hora >= HoraFull
        //
        // Algoritmo: varre para trás (até 60 dias) procurando o último
        // dia de FULL cuja HoraFull já passou. Essa data é o início do
        // ciclo atual e portanto o "dia lógico".
        //
        // Assim, o dia lógico SÓ muda quando um novo FULL é executado,
        // independentemente de quantos dias corridos se passaram.
        // ================================================================
        // ================================================================
        // ESTRATÉGIA ADAPTATIVA DE RECOVERY MODEL
        //
        // Avalia o tamanho do banco e ajusta o Recovery Model automaticamente:
        //
        //   TamanhoDadosGB < ThresholdSimpleGB (padrão 30GB)
        //     → garante SIMPLE + zera log se estava em FULL
        //     → rotina: FULL semanal + DIFERENCIAL a cada ciclo (comportamento atual)
        //
        //   TamanhoDadosGB >= ThresholdSimpleGB
        //     → registra necessidade de FULL Recovery + backup de log
        //     → ATENÇÃO: rotina de backup de LOG ainda não implementada
        //     → comportamento atual (diferencial) mantido até implementação
        //
        // Esta avaliação roda uma vez por execução, antes de qualquer backup.
        // A mudança de Recovery Model é idempotente — se já está correto, não faz nada.
        //
        // FUTURO — quando implementar backup de LOG:
        //   Substituir o bloco "banco >= threshold" por:
        //     if (recovery != "FULL") SetRecoveryFull();
        //     // gerar LOG em vez de diferencial no BackupHoje()
        //   Ver comentário em SqlHelper.cs → método BackupLog() (comentado)
        // ================================================================
        // ================================================================
        // GRAVAR DOCUMENTAÇÃO DA ESTRATÉGIA NO CICLO
        // Cria estrategia.txt dentro da pasta do ciclo para rastreabilidade.
        // ================================================================
        private void GravarDocumentacaoEstrategia(
            string pasta, string estrategia, string motivo,
            decimal tamanhoGB, decimal percentualModificado, string recovery)
        {
            try
            {
                Directory.CreateDirectory(pasta);
                var arquivo = Path.Combine(pasta, "estrategia.txt");
                var linhas  = new[]
                {
                    "╔══════════════════════════════════════════════════════╗",
                    "║         DOCUMENTAÇÃO DE ESTRATÉGIA DE BACKUP         ║",
                    "╚══════════════════════════════════════════════════════╝",
                    "",
                    $"ESTRATÉGIA    : {estrategia}",
                    $"MOTIVO        : {motivo}",
                    "",
                    $"BANCO         : {_cfg.DbName}",
                    $"TAMANHO DADOS : {tamanhoGB:F3} GB",
                    $"% MODIFICADO  : {percentualModificado:F1}% (desde o último FULL)",
                    $"RECOVERY MODEL: {recovery}",
                    "",
                    $"AVALIADO EM   : {DateTime.Now:dd/MM/yyyy HH:mm:ss}",
                    $"THRESHOLD GB  : {_cfg.ThresholdSimpleGB} GB",
                    $"THRESHOLD MOD : {_cfg.ThresholdModificadoPercent}%",
                    "",
                    "REGRA APLICADA:",
                    // 'estrategia' aqui é a string de exibição ("FULL + LOG de Transação"
                    // ou "SIMPLE + Diferencial"), não o código interno "Full"/"Simple"
                    estrategia.Contains("FULL", StringComparison.OrdinalIgnoreCase)
                        ? "  → Banco com alta escrita ou tamanho elevado.\r\n    Usando FULL Recovery + LOG de transação.\r\n    Cada LOG captura apenas o delta desde o LOG anterior."
                        : "  → Banco com escrita moderada e tamanho reduzido.\r\n    Usando SIMPLE Recovery + Diferencial.\r\n    Cada diferencial captura tudo desde o FULL.",
                };
                File.WriteAllLines(arquivo, linhas, System.Text.Encoding.UTF8);
                Logger.Info($"[Estratégia] Documentação gravada → {arquivo}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Estratégia] Não foi possível gravar estrategia.txt: {ex.Message}");
            }
        }

        // ================================================================
        // AVALIAÇÃO DE ESTRATÉGIA — UNIDIRECIONAL
        //
        // REGRA ABSOLUTA: SIMPLE → FULL é automático. FULL → SIMPLE NUNCA.
        //
        // Uma vez que o banco entra em FULL + LOG, permanece assim para sempre,
        // mesmo que os thresholds caiam abaixo dos limites configurados.
        // Mesmo que alguém mude manualmente para SIMPLE no Management Studio,
        // o motor detecta e força de volta para FULL na próxima execução.
        //
        // Decisão por ordem de prioridade:
        //   1. Recovery atual é FULL → mantém FULL (nunca reverte)
        //   2. Tamanho >= ThresholdSimpleGB → muda para FULL
        //   3. Percentual modificado >= ThresholdModificadoPercent → muda para FULL
        //   4. Nenhuma condição → mantém SIMPLE
        // ================================================================
        // ================================================================
        // AVALIAÇÃO DE ESTRATÉGIA — v3 (SEGURA)
        //
        // REGRA FUNDAMENTAL: o motor NUNCA muda o Recovery Model sozinho.
        //
        // Motivo: a transição automática SIMPLE→FULL gerava BACKUP FULL
        // imediato para estabelecer a cadeia de LOG — podendo ocorrer em
        // horário de pico e travar a produção. Além disso, o cálculo de
        // percentual modificado incluía o arquivo de log (.ldf), inflando
        // artificialmente o valor e causando transições falsas.
        //
        // Comportamento novo:
        //   1. Se o SQL Server estiver em FULL (configurado manualmente):
        //      → mantém FULL, faz LOG de transação — comportamento correto
        //   2. Se o SQL Server estiver em SIMPLE:
        //      → mantém SIMPLE, faz diferencial — sem qualquer mudança
        //      → se tamanho/escrita ultrapassar threshold: envia ALERTA
        //        (Telegram + Monitor) para o administrador decidir
        //   3. Nunca executa BACKUP FULL fora do ciclo planejado (DiasFull+HoraFull)
        //
        // Para colocar um banco em FULL+LOG manualmente:
        //   1. No SSMS: ALTER DATABASE [banco] SET RECOVERY FULL
        //   2. O motor detecta FULL na próxima execução e passa a fazer LOG
        //   3. O estrategia_lock.txt NÃO é mais necessário — o Recovery Model
        //      do SQL Server é a fonte de verdade
        // ================================================================
        private void AvaliarEstrategia()
        {
            // ── PASSO 0: decide a estratégia PRIMEIRO, isolado de qualquer outra
            // operação que possa falhar (telemetria, memória, thresholds, gravação
            // de documentação). Isso evita o bug em que uma falha TARDIA (ex.:
            // timeout/lock por execução concorrente) caía no catch geral e o
            // fallback acabava assumindo "Simple" às cegas — mesmo com o banco
            // genuinamente em FULL — gerando registros inconsistentes no monitor
            // (Estrategia=Simple ao lado de alertas típicos de FULL+LOG, como
            // "Cadeia de LOG quebrada"/"FULL de emergência").
            string recovery;
            try
            {
                recovery = _sql.GetRecoveryModel();
            }
            catch (Exception exRecovery)
            {
                Logger.Warn($"[Estratégia] Falha ao consultar Recovery Model — mantendo estratégia anterior ('{_estrategia}'), sem adivinhar: {exRecovery.Message}");
                return;
            }

            _estrategia = (recovery == "FULL" || recovery == "BULK_LOGGED") ? "Full" : "Simple";
            Logger.Info($"[Estratégia] Recovery Model atual: {recovery} → estratégia = {_estrategia}");

            // ── PASSO 1: telemetria, thresholds, memória e documentação ──
            // Nada aqui pode alterar _estrategia — já foi decidida acima com
            // base no dado real e definitivo (Recovery Model do sys.databases).
            try
            {
                var tamanhoGB            = _sql.GetTamanhoDbGB();
                var percentualModificado = _cfg.ThresholdModificadoPercent > 0
                                            ? _sql.GetPercentualModificado()
                                            : 0m;

                Logger.Info($"[Estratégia] Banco: {tamanhoGB:F3} GB | Modificado: {percentualModificado:F1}% | Recovery: {recovery}");
                Logger.Info($"[Estratégia] Thresholds → Tamanho: {_cfg.ThresholdSimpleGB} GB | Modificação: {_cfg.ThresholdModificadoPercent}%");

                var pastaDocCiclo = Path.Combine(_cfg.PastaBase, $"ciclo_{_hoje}");

                // ── CASO 1: SQL Server já está em FULL (configurado manualmente) ──
                // Motor respeita a decisão e faz LOG de transação.
                // Nenhuma ação adicional — apenas documenta e segue.
                if (_estrategia == "Full")
                {
                    Logger.Info($"[Estratégia] Recovery {recovery} detectado — modo FULL+LOG ativo.");
                    Logger.Info("[Estratégia] Configurado manualmente no SQL Server — motor respeita e gera LOG de transação.");
                    GravarDocumentacaoEstrategia(pastaDocCiclo, "FULL + LOG de Transação",
                        $"Recovery Model {recovery} configurado no SQL Server",
                        tamanhoGB, percentualModificado, recovery);

                    // Avalia se o FULL+LOG ainda é necessário para este banco —
                    // alerta o DBA (nunca muda nada sozinho).
                    AvaliarReversaoParaSimple(tamanhoGB, percentualModificado);

                    AvaliarMemoria();
                    return;
                }

                // ── CASO 2: SQL Server em SIMPLE — mantém SIMPLE sempre ──
                // Motor nunca muda o Recovery Model automaticamente.
                // Se thresholds ultrapassados: envia alerta para o administrador.

                // Verifica se algum threshold foi ultrapassado para alertar
                var alertas = new List<string>();

                if (_cfg.ThresholdSimpleGB > 0 && tamanhoGB >= _cfg.ThresholdSimpleGB)
                    alertas.Add($"Tamanho {tamanhoGB:F1} GB ≥ {_cfg.ThresholdSimpleGB} GB configurado");

                if (_cfg.ThresholdModificadoPercent > 0 && percentualModificado >= _cfg.ThresholdModificadoPercent)
                    alertas.Add($"Escrita {percentualModificado:F1}% ≥ {_cfg.ThresholdModificadoPercent}% configurado");

                if (alertas.Any())
                {
                    // Threshold ultrapassado — alerta mas NÃO muda nada
                    var motivoAlerta = string.Join(" | ", alertas);
                    Logger.Warn($"[Estratégia] Threshold atingido — {motivoAlerta}");
                    Logger.Warn("[Estratégia] AÇÃO NECESSÁRIA: considere mudar para FULL+LOG manualmente.");
                    Logger.Warn("[Estratégia] Motor permanece em SIMPLE — diferencial será gerado normalmente.");

                    var msgAlerta =
                        $"⚠️ Banco pode se beneficiar de FULL+LOG — {_cfg.DbName}\n" +
                        $"  Motivo  : {motivoAlerta}\n" +
                        $"  Status  : motor permanece em SIMPLE+Diferencial (sem mudança automática)\n" +
                        $"  Ação    : se desejar FULL+LOG, execute no SSMS:\n" +
                        $"            ALTER DATABASE [{_cfg.DbName}] SET RECOVERY FULL\n" +
                        $"            O motor detectará na próxima execução e passará a gerar LOGs.";
                    _telegram?.EnviarAlerta(msgAlerta);
                    _monitor?.EnviarAlerta(msgAlerta, _estrategia, "AlertaThreshold");

                    GravarDocumentacaoEstrategia(pastaDocCiclo, "SIMPLE + Diferencial",
                        $"Threshold atingido mas transição automática desativada — {motivoAlerta}",
                        tamanhoGB, percentualModificado, recovery);
                }
                else
                {
                    // Normal — abaixo dos thresholds
                    var motivoSimple = $"Tamanho {tamanhoGB:F1} GB < {_cfg.ThresholdSimpleGB} GB " +
                                      $"e modificação {percentualModificado:F1}% < {_cfg.ThresholdModificadoPercent}%";
                    Logger.Info($"[Estratégia] SIMPLE mantido — {motivoSimple}");
                    GravarDocumentacaoEstrategia(pastaDocCiclo, "SIMPLE + Diferencial",
                        motivoSimple, tamanhoGB, percentualModificado, recovery);
                }

                // Verifica log inflado (herança de época anterior em FULL)
                if (_cfg.ThresholdLogPercent > 0)
                {
                    var logGB    = _sql.GetTamanhoLogGB();
                    var limiteGB = tamanhoGB * _cfg.ThresholdLogPercent / 100m;
                    if (logGB > limiteGB)
                    {
                        Logger.Warn($"[Estratégia] Log {logGB:F3} GB > limite {limiteGB:F3} GB — executando shrink...");
                        var msgShrink =
                            $"⚠️ Log físico grande detectado — {_cfg.DbName}\n" +
                            $"  Log atual : {logGB:F3} GB\n" +
                            $"  Limite    : {limiteGB:F3} GB ({_cfg.ThresholdLogPercent}% dos dados)\n" +
                            $"  Ação      : SHRINKFILE (banco em SIMPLE — sem risco à cadeia de LOG)";
                        _telegram?.EnviarAlerta(msgShrink);
                        _monitor?.EnviarAlerta(msgShrink, _estrategia, "ShrinkLogSimpleGrande");
                        _sql.ShrinkLog();
                        Logger.Ok("[Estratégia] Shrink concluído.");
                    }
                }

                AvaliarMemoria();
            }
            catch (Exception ex)
            {
                // _estrategia já foi determinada corretamente no Passo 0, com base
                // no Recovery Model real (sys.databases). Uma falha aqui é apenas
                // de telemetria/alertas/documentação — NÃO deve e NÃO pode mais
                // sobrescrever a estratégia já decidida corretamente.
                Logger.Warn($"[Estratégia] Falha em telemetria/alertas (não crítico — estratégia '{_estrategia}' mantida, baseada no Recovery Model real '{recovery}'): {ex.Message}");
            }
        }

        // ================================================================
        // AVALIAÇÃO REVERSA — FULL+LOG pode não ser mais necessário?
        //
        // Muitos bancos ficam configurados em FULL "históricamente" (alguém
        // configurou um dia, ou veio assim de fábrica) sem que o perfil atual
        // do banco (tamanho/escrita) realmente justifique o overhead de
        // manter e monitorar o LOG de transação. O sintoma mais comum é o
        // log físico crescendo sem necessidade real de point-in-time recovery.
        //
        // Reaproveita DE PROPÓSITO os MESMOS thresholds que recomendam
        // Simple→Full (ThresholdSimpleGB / ThresholdModificadoPercent), só que
        // em sentido inverso — assim o alerta JÁ NASCE configurável remotamente
        // pelo monitor (esses dois campos já são sincronizados via ConfigSync,
        // ver AplicarRemoto/PersistirNoJson), sem precisar mexer em nada lá.
        //
        // Critério: só sugere reversão se TODOS os thresholds configurados
        // (>0) indicarem que o banco está abaixo deles — ou seja, nem o
        // tamanho nem a taxa de escrita justificam FULL+LOG. Se nenhum
        // threshold estiver configurado, não opina (sem achismo).
        //
        // Apenas ALERTA — o motor jamais muda o Recovery Model sozinho.
        // ================================================================
        private void AvaliarReversaoParaSimple(decimal tamanhoGB, decimal percentualModificado)
        {
            try
            {
                if (_cfg.ThresholdSimpleGB <= 0 && _cfg.ThresholdModificadoPercent <= 0)
                    return; // nenhum threshold configurado — motor não opina

                // Throttle: no máximo 1 alerta por dia para não poluir o histórico.
                // Usa arquivo em disco (PastaBase\.alerta_reversao) para persistir
                // entre execuções — o motor é um novo processo a cada disparo.
                if (JaEnviouAlertaReversaoHoje())
                    return;

                var criterios     = new List<string>();
                var atendeTamanho = true;
                var atendeEscrita = true;

                if (_cfg.ThresholdSimpleGB > 0)
                {
                    atendeTamanho = tamanhoGB < _cfg.ThresholdSimpleGB;
                    criterios.Add($"Tamanho atual {tamanhoGB:F1} GB (limite configurado para FULL: {_cfg.ThresholdSimpleGB} GB)");
                }

                if (_cfg.ThresholdModificadoPercent > 0)
                {
                    atendeEscrita = percentualModificado < _cfg.ThresholdModificadoPercent;
                    criterios.Add($"Escrita diária {percentualModificado:F1}% (limite configurado para FULL: {_cfg.ThresholdModificadoPercent}%)");
                }

                // Só sugere reversão se NENHUM dos critérios configurados justificar o FULL
                if (!atendeTamanho || !atendeEscrita)
                    return;

                var logGB = _sql.GetTamanhoLogGB();

                Logger.Warn($"[Estratégia] Banco em FULL+LOG aparenta não precisar mais — {string.Join(" | ", criterios)} | Log físico atual: {logGB:F3} GB");

                var msgReversao =
                    $"💡 Banco em FULL+LOG pode não precisar mais — {_cfg.DbName}\n" +
                    $"  {string.Join("\n  ", criterios)}\n" +
                    $"  Log físico atual : {logGB:F3} GB\n" +
                    $"  Situação   : este banco está em FULL+LOG (gera LOG de transação a cada execução),\n" +
                    $"               mas seu perfil atual (tamanho/escrita) está abaixo dos limites\n" +
                    $"               configurados para justificar essa estratégia — sinal de que talvez\n" +
                    $"               não precise de recuperação pontual (point-in-time recovery).\n" +
                    $"  Status     : motor permanece em FULL+LOG — nenhuma mudança automática foi feita.\n" +
                    $"  Avaliação  : CABE AO DBA decidir — avalie se este banco realmente precisa de\n" +
                    $"               restauração para um instante exato (ex.: sistemas financeiros/\n" +
                    $"               transacionais críticos). Se NÃO precisar, mudar para SIMPLE reduz\n" +
                    $"               o crescimento do log físico e simplifica a manutenção.\n" +
                    $"  Como mudar : no SSMS → ALTER DATABASE [{_cfg.DbName}] SET RECOVERY SIMPLE\n" +
                    $"               (o motor detecta automaticamente na próxima execução e passa a\n" +
                    $"               gerar diferenciais em vez de LOGs; o log físico poderá ser\n" +
                    $"               truncado/encolhido normalmente depois da troca)\n" +
                    $"  Atenção    : a troca quebra a cadeia de LOGs do ciclo atual — planeje para\n" +
                    $"               próximo ao FULL agendado, evitando perda de cobertura.";

                // _telegram já posta em /api/backup com ClienteNome + tamanhos reais.
                // _monitor postaria em /evento (sem tamanhos, ClienteNome vazio) →
                // criaria linha duplicada com dados incompletos no histórico.
                _telegram?.EnviarAlerta(msgReversao, "SugestaoReversaoSimple");
                GravarAlertaReversaoHoje(); // marca arquivo para throttle de 1 dia
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Estratégia] Falha ao avaliar reversão para SIMPLE (não crítico): {ex.Message}");
            }
        }

        // ================================================================
        // CONTROLE DE MEMÓRIA (Standard / Enterprise)
        // ================================================================
        private void AvaliarMemoria()
        {
            if (_cfg.ReservaMemoriaPercent <= 0)
            {
                Logger.Info("[Memória] ReservaMemoriaPercent = 0 — ajuste desativado.");
                return;
            }

            // Enterprise 2022+ gerencia max server memory automaticamente (Intelligent Memory).
            // Sobrescrever esse valor manualmente conflita com o mecanismo interno do SQL Server.
            if (_caps.IntelligentMemory)
            {
                Logger.Info("[Memória] SQL Server 2022+ Enterprise — Intelligent Memory Management ativo. " +
                            "Ajuste manual de max_server_memory ignorado para evitar conflito.");
                return;
            }

            try
            {
                var edicao = _sql.GetEdicaoSqlServer();

                // Express já tem limite hardcoded — não toca
                if (edicao.Contains("Express", StringComparison.OrdinalIgnoreCase))
                {
                    Logger.Info($"[Memória] Edição Express — ajuste de memória não aplicável.");
                    return;
                }

                var ramTotalMB = _sql.GetRamTotalMB();
                var (ajustou, limiteMB, anteriorMB, erro) = _sql.AjustarMaxMemoria(_cfg.ReservaMemoriaPercent);

                if (erro != null)
                {
                    Logger.Warn($"[Memória] Falha ao ajustar (não crítico): {erro}");
                    return;
                }

                if (ajustou)
                {
                    var msg =
                        $"⚙️ Memória SQL Server ajustada — {_cfg.DbName}\n" +
                        $"  Servidor  : {edicao}\n" +
                        $"  RAM total : {ramTotalMB:N0} MB\n" +
                        $"  Antes     : {anteriorMB:N0} MB\n" +
                        $"  Agora     : {limiteMB:N0} MB ({_cfg.ReservaMemoriaPercent}% da RAM)\n" +
                        $"  Motivo    : valor anterior acima do limite configurado";

                    Logger.Warn($"[Memória] Ajustado {anteriorMB:N0} MB → {limiteMB:N0} MB ({_cfg.ReservaMemoriaPercent}% de {ramTotalMB:N0} MB).");
                    _telegram?.EnviarAlerta(msg);
                    _monitor?.EnviarAlerta(msg, _estrategia, "AjusteMemoria");
                }

                // ── PLE — pressão de memória ──────────────────────────
                var ple = _sql.GetPleSegundos();
                Logger.Info($"[Memória] PLE = {ple}s (mínimo saudável: 300s).");

                if (ple < 300)
                {
                    var msgPle =
                        $"⚠️ Pressão de memória detectada — {_cfg.DbName}\n" +
                        $"  PLE atual  : {ple}s\n" +
                        $"  PLE mínimo : 300s\n" +
                        $"  RAM total  : {ramTotalMB:N0} MB\n" +
                        $"  Max memory : {limiteMB:N0} MB\n" +
                        $"  Servidor   : {edicao}\n" +
                        $"  Ação       : avaliar aumento de RAM ou redução de carga";

                    Logger.Warn($"[Memória] PLE {ple}s < 300s — pressão de memória!");
                    _telegram?.EnviarAlerta(msgPle);
                    _monitor?.EnviarAlerta(msgPle, _estrategia, "PressaoMemoria");
                }
            }
            catch (Exception ex)
            {
                // Falha silenciosa — nunca interrompe o backup
                Logger.Warn($"[Memória] Falha na avaliação (não crítico): {ex.Message}");
            }
        }

        private string CalcularDiaLogico()
        {
            var agora = DateTime.Now;

            if (!TimeSpan.TryParse(_cfg.HoraFull, out var horaFull))
                horaFull = new TimeSpan(1, 0, 0); // fallback 01:00 se HoraFull inválido

            var diasFull = _cfg.DiasFull; // ex: ["Segunda","Quarta","Sexta"]

            // Varre do dia atual para trás, até 60 dias
            for (int i = 0; i <= 60; i++)
            {
                var data     = agora.Date.AddDays(-i);
                var nomeDia  = NomeDiaSemana(data.DayOfWeek);

                if (!diasFull.Contains(nomeDia)) continue;

                // Dia de FULL encontrado — verifica se a HoraFull já passou
                var fullPlanejado = data.Add(horaFull);

                if (agora >= fullPlanejado)
                {
                    // Este é o início do ciclo atual
                    Logger.Info($"Início do ciclo detectado: {data:dd/MM/yyyy} ({nomeDia}) às {horaFull:hh\\:mm}");
                    return data.ToString("ddMMyyyy");
                }
                // Ainda não chegou a hora do FULL nesse dia → continua procurando para trás
            }

            // Fallback (não deve ocorrer em uso normal — significa que DiasFull está vazio
            // ou nenhum FULL foi planejado nos últimos 60 dias)
            Logger.Warn("Não foi possível determinar o início do ciclo. Usando data atual como fallback.");
            return agora.Date.ToString("ddMMyyyy");
        }

        // ================================================================
        // ATUALIZAR CICLO PARA HOJE — chamado quando um FULL é criado fora
        // do dia agendado (bootstrap, segurança). O nome do ciclo passa a
        // refletir a data real em que a cobertura começa, não a data teórica
        // calculada pelo CalcularDiaLogico.
        // Se já existir pasta com a data de hoje, adiciona _HHmm para evitar
        // colisão (mesmo comportamento de QuebrarCiclo).
        // A pasta lógica anterior (vazia) é removida.
        // ================================================================
        private string AtualizarCicloParaHoje(string pastaAntiga)
        {
            var novoId    = DateTime.Now.Date.ToString("ddMMyyyy");
            var novaPasta = Path.Combine(_cfg.PastaBase, $"ciclo_{novoId}");

            // Colisão: já existe pasta com a data de hoje → adiciona hora
            if (Directory.Exists(novaPasta) &&
                !string.Equals(novaPasta, pastaAntiga, StringComparison.OrdinalIgnoreCase))
            {
                novoId    = DateTime.Now.ToString("ddMMyyyy_HHmm");
                novaPasta = Path.Combine(_cfg.PastaBase, $"ciclo_{novoId}");
            }

            _hoje = novoId;
            Directory.CreateDirectory(novaPasta);

            // Remove pasta lógica anterior se estiver vazia
            if (!string.Equals(novaPasta, pastaAntiga, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(pastaAntiga)
                && !Directory.GetFileSystemEntries(pastaAntiga).Any())
            {
                Directory.Delete(pastaAntiga);
                Logger.Info($"[Ciclo] Pasta lógica removida (vazia): {Path.GetFileName(pastaAntiga)}");
            }

            Logger.Info($"[Ciclo] Ciclo atualizado para {_hoje} (data real do FULL)");
            return novaPasta;
        }

        // ================================================================
        // BOOTSTRAP — verifica se existe algum FULL local anterior
        //
        // Usado para distinguir dois cenários quando o ciclo está vazio:
        //
        //   (A) Ciclo em espera — há FULL em outro ciclo ou ZIP compactado.
        //       Neste caso: aguarda o dia/hora configurado para o próximo FULL.
        //
        //   (B) Primeira execução — nenhum FULL em lugar algum.
        //       Neste caso: cria FULL imediatamente (bootstrap), sem esperar.
        //       A trava de janela não se aplica — não há ciclo a proteger.
        //
        // Verifica: pastas ciclo_* com _full_*.bak + zips de ciclos anteriores.
        // NÃO verifica msdb — um FULL via SSMS não possui o arquivo .bak local
        // e não pode ser base para os incrementais deste motor.
        // ================================================================
        private bool TemFullLocalEmQualquerLugar()
        {
            try
            {
                // Procura _full_*.bak em qualquer subpasta de PastaBase
                if (Directory.Exists(_cfg.PastaBase))
                {
                    var fulls = Directory.GetFiles(
                        _cfg.PastaBase, $"*_full_*.bak", SearchOption.AllDirectories);
                    if (fulls.Length > 0)
                    {
                        Logger.Info($"[Bootstrap] FULL local encontrado: {fulls[0]}");
                        return true;
                    }
                }

                // Procura ZIPs de ciclos anteriores (ciclo compactado = FULL já ocorreu)
                // Verifica zip\ (ciclos normais) e zip\quebras\ (ciclos quebrados)
                foreach (var pastaZip in new[] { _cfg.PastaZip, _cfg.PastaZipQuebras })
                {
                    if (!Directory.Exists(pastaZip)) continue;
                    var zips = Directory.GetFiles(pastaZip, "*.zip");
                    if (zips.Length > 0)
                    {
                        Logger.Info($"[Bootstrap] ZIP de ciclo anterior encontrado: {Path.GetFileName(zips[0])}");
                        return true;
                    }
                }

                Logger.Info("[Bootstrap] Nenhum FULL local ou ZIP anterior encontrado.");
                return false;
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Bootstrap] Erro ao verificar FULL local: {ex.Message} — assumindo bootstrap.");
                return false; // em caso de erro, permite o bootstrap (mais seguro)
            }
        }

        // Retorna o nome do dia da semana em português (igual ao bat)
        private static string NomeDiaSemana(DayOfWeek dow) => dow switch
        {
            DayOfWeek.Sunday    => "Domingo",
            DayOfWeek.Monday    => "Segunda",
            DayOfWeek.Tuesday   => "Terça",
            DayOfWeek.Wednesday => "Quarta",
            DayOfWeek.Thursday  => "Quinta",
            DayOfWeek.Friday    => "Sexta",
            DayOfWeek.Saturday  => "Sábado",
            _                   => ""
        };

        private static string DiaSemanaAtual()
        {
            return NomeDiaSemana(DateTime.Now.DayOfWeek);
        }

        // ================================================================
        // JANELA SEGURA PARA FULL
        //
        // Um FULL só pode ser executado fora do ciclo planejado (emergência)
        // se estiver dentro da janela configurada em JanelaFullInicio/Fim.
        // Isso garante que nunca haverá FULL em horário de pico de produção.
        //
        // Se JanelaFullInicio não estiver configurado, usa HoraFull ± 2h
        // como janela padrão.
        // ================================================================
        private bool DentroJanelaFull()
        {
            var agora = DateTime.Now.TimeOfDay;

            // Usa janela explícita se configurada
            if (!string.IsNullOrWhiteSpace(_cfg.JanelaFullInicio) &&
                !string.IsNullOrWhiteSpace(_cfg.JanelaFullFim) &&
                TimeSpan.TryParse(_cfg.JanelaFullInicio, out var inicio) &&
                TimeSpan.TryParse(_cfg.JanelaFullFim,   out var fim))
            {
                if (fim > inicio)
                    return agora >= inicio && agora <= fim;
                else
                    // Janela que cruza meia-noite (ex: 22:00 → 06:00)
                    return agora >= inicio || agora <= fim;
            }

            // Fallback: usa HoraFull ± 2h
            if (TimeSpan.TryParse(_cfg.HoraFull, out var horaFull))
            {
                var janelaInicio = horaFull.Subtract(TimeSpan.FromHours(1));
                var janelaFim    = horaFull.Add(TimeSpan.FromHours(3));
                if (janelaInicio < TimeSpan.Zero) janelaInicio = TimeSpan.Zero;
                return agora >= janelaInicio && agora <= janelaFim;
            }

            // Sem config → não permite FULL de emergência
            return false;
        }

        private void AguardarJanelaFull(string contexto)
        {
            if (DentroJanelaFull()) return;

            var msg =
                $"⏳ FULL de emergência adiado — fora da janela segura — {_cfg.DbName}\n" +
                $"  Contexto : {contexto}\n" +
                $"  Janela   : {_cfg.JanelaFullInicio ?? "HoraFull±1h"} → {_cfg.JanelaFullFim ?? "HoraFull+3h"}\n" +
                $"  Ação     : operação adiada — será executada na próxima janela\n" +
                $"  Impacto  : diferencial/LOG será gerado normalmente neste ciclo";
            Logger.Warn($"[JanelaFull] {msg}");
            _telegram?.EnviarAlerta(msg);
            _monitor?.EnviarAlerta(msg, _estrategia, "FullAdiado");
        }

        // ================================================================
        // AGUARDAR OPERAÇÕES
        // Espera até que nenhum BACKUP/RESTORE esteja em andamento.
        // Timeout de 2 horas: evita loop infinito se operação travar no SQL Server.
        // ================================================================
        private void AguardarOperacoes()
        {
            Logger.Sep();
            Logger.Info("Verificando operações BACKUP/RESTORE em andamento...");

            var iniciou   = DateTime.Now;
            var maxEspera = TimeSpan.FromHours(2);

            while (true)
            {
                if (_sql.OperacoesEmAndamento() == 0)
                {
                    Logger.Ok("Livre para prosseguir.");
                    break;
                }

                var esperado = DateTime.Now - iniciou;
                if (esperado >= maxEspera)
                {
                    var msg = $"⚠️ Operação BACKUP/RESTORE em andamento há {esperado.TotalMinutes:F0} min " +
                              $"— timeout atingido, prosseguindo mesmo assim — {_cfg.DbName}";
                    Logger.Warn($"[AguardarOperacoes] {msg}");
                    _telegram?.EnviarAlerta(msg);
                    break;
                }

                Logger.Warn($"Operação em andamento. Aguardando 30s... " +
                            $"({esperado.TotalMinutes:F0}min/{maxEspera.TotalHours:F0}h máx)");
                Thread.Sleep(30_000);
            }
        }

        // ================================================================
        // COMPACTAR CICLO ANTERIOR
        // Busca T-1, T-2 ... T-MAX_DIAS_ANTERIORES até achar pasta com _full_*.bak
        // A pasta do ciclo usa a DATA DO FULL como nome (ddMMyyyy),
        // então a busca por dias consecutivos sempre funciona pois
        // MaxDiasAnteriores cobre a janela máxima entre dois FULLs.
        // ================================================================
        private void CompactarDiaAnterior()
        {
            Logger.Sep();
            Logger.Info($"Buscando ciclo anterior para compactar (máx {_cfg.MaxDiasAnteriores} ciclos)...");

            var baseDate   = DateTime.ParseExact(_hoje, "ddMMyyyy", null);
            string? diaAnterior = null;
            string? pastaAnterior = null;

            for (int i = 1; i <= _cfg.MaxDiasAnteriores; i++)
            {
                var data  = baseDate.AddDays(-i).ToString("ddMMyyyy");
                var pasta = Path.Combine(_cfg.PastaBase, $"ciclo_{data}");

                // Cobre também variantes com sufixo de hora: ciclo_ddMMyyyy_HHmm
                // (geradas pelo QuebrarCiclo ou AtualizarCicloParaHoje)
                if (!Directory.Exists(pasta))
                {
                    pasta = Directory.GetDirectories(_cfg.PastaBase, $"ciclo_{data}_*")
                                     .OrderByDescending(d => d)
                                     .FirstOrDefault() ?? string.Empty;
                    if (string.IsNullOrEmpty(pasta)) continue;
                }

                // Procura qualquer _full_*.bak dentro da pasta
                var full = Directory.GetFiles(pasta, $"{_cfg.DbName}_full_*.bak")
                                    .FirstOrDefault();
                if (full == null) continue;

                // diaAnterior usa o nome completo da pasta (pode ter sufixo _HHmm)
                diaAnterior   = Path.GetFileName(pasta).Substring(6); // remove "ciclo_"
                pastaAnterior = pasta;
                Logger.Info($"Ciclo anterior encontrado: {Path.GetFileName(pasta)} (T-{i})");
                break;
            }

            if (diaAnterior == null)
            {
                Logger.Info("Nenhum ciclo anterior encontrado. Nada a compactar.");
                return;
            }

            // Localiza o arquivo full real (nome pode variar)
            var fullRef   = Directory.GetFiles(pastaAnterior!, $"{_cfg.DbName}_full_*.bak")
                                     .OrderByDescending(f => f).First();
            var infoMsdb  = _sql.GetUltimoBackupMsdb();
            var dataLocal = new FileInfo(fullRef).LastWriteTime;

            // Detecta quebra: o msdb tem um FULL mais recente que o arquivo local.
            // A comparação primária é por caminho+data. A comparação secundária usa
            // LSN para cobrir casos onde LastWriteTime foi alterado (cópia, relógio
            // desajustado) e geraria falso negativo na comparação de datas.
            // Tolerância de 5 min: em bancos com alto I/O, o DataFim do msdb pode
            // ser ligeiramente posterior ao LastWriteTime do arquivo (overhead de
            // filesystem/RAID), o que gerava QuebrarCiclo falso → loop Full+Full.
            bool quebraPorData = infoMsdb != null && infoMsdb.IsFull &&
                                 infoMsdb.DataFim > dataLocal.AddMinutes(5);
            bool quebraPorLsn  = false;

            if (!quebraPorData && infoMsdb != null && infoMsdb.IsFull)
            {
                // Só verifica LSN se a data não detectou quebra — evita dupla detecção
                var (lsnValido, lsnMsg) = _sql.ValidarBaseIncremental(fullRef);
                if (!lsnValido)
                {
                    Logger.Warn($"[LSN] Ciclo anterior — {lsnMsg}");
                    quebraPorLsn = true;
                }
            }

            if (quebraPorData || quebraPorLsn)
            {
                var motivo = quebraPorData ? "FULL externo mais recente (data)" : "LSN divergente";
                // Quebra detectada no ciclo anterior — compacta com marcação especial
                Logger.Alert($"Rotina quebrada detectada no ciclo anterior ({diaAnterior}) — {motivo}!");
                CompactarCicloQuebrado(pastaAnterior!, diaAnterior!, infoMsdb!, fullRef, dataLocal);
            }
            else
            {
                // Rotina normal: gera diferencial final antes de compactar
                CompactarCicloNormal(pastaAnterior!, diaAnterior!);
            }
        }

        // ================================================================
        // COMPACTAR PASTA DO CICLO
        // Ciclos normais  → zip\DDMMYYYY.zip
        // Ciclos quebrados → zip\quebras\quebra_DDMMYYYY.zip
        // ================================================================
        private void CompactarPastaDia(string pasta, string data, bool quebra = false)
        {
            var pastaDestino = quebra ? _cfg.PastaZipQuebras : _cfg.PastaZip;
            Directory.CreateDirectory(pastaDestino);

            var nomeZip = quebra ? $"quebra_{data}.zip" : $"{data}.zip";
            var zipPath = Path.Combine(pastaDestino, nomeZip);

            Logger.Info($"Compactando ciclo_{data} → {(quebra ? "quebras\\" : "")}{nomeZip}");
            ZipHelper.CompactarPasta(pasta, zipPath);
            Logger.Ok($"Compactado: {nomeZip}");

            Directory.Delete(pasta, recursive: true);
            Logger.Info($"Pasta removida: ciclo_{data}");
        }

        // ================================================================
        // BACKUP DE HOJE (ciclo atual)
        //
        // Com o novo dia lógico baseado em DiasFull+HoraFull:
        //   - Quando o dia lógico muda (novo FULL planejado) → pasta nova → sem full → cria FULL
        //   - Enquanto estiver no mesmo ciclo → pasta tem full → gera incremental
        //   - Detecção de FULL externo → quebra de ciclo
        // ================================================================
        private void BackupHoje()
        {
            Logger.Sep();
            Logger.Info($"Iniciando rotina do ciclo: ciclo_{_hoje}");

            var pastaHoje = Path.Combine(_cfg.PastaBase, $"ciclo_{_hoje}");
            Directory.CreateDirectory(pastaHoje);

            // Redirect: se não há FULL na pasta calculada, procura ciclo ativo com data
            // posterior ao dia lógico. Ocorre quando uma quebra criou ciclo_ddMMyyyy_HHmm
            // em data diferente de _hoje (ex: quebra após meia-noite).
            try
            {
                bool temFullNaPastaAtual = Directory.GetFiles(pastaHoje, $"{_cfg.DbName}_full_*.bak").Any();
                if (!temFullNaPastaAtual && Directory.Exists(_cfg.PastaBase))
                {
                    DateTime? dataRef = _hoje.Length >= 8 &&
                        DateTime.TryParseExact(_hoje[..8], "ddMMyyyy",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var dr)
                        ? dr : (DateTime?)null;

                    if (dataRef.HasValue)
                    {
                        var candidato = Directory.GetDirectories(_cfg.PastaBase, "ciclo_*")
                            .Where(d =>
                            {
                                // Ignora a própria pasta lógica (vazia, recém-criada)
                                if (string.Equals(d, pastaHoje, StringComparison.OrdinalIgnoreCase))
                                    return false;
                                var nome = Path.GetFileName(d);
                                if (nome.Length < 14) return false;
                                // Aceita >= mesma data: cobre ciclo_ddMMyyyy_HHmm do mesmo dia
                                return DateTime.TryParseExact(nome.Substring(6, 8), "ddMMyyyy",
                                           System.Globalization.CultureInfo.InvariantCulture,
                                           System.Globalization.DateTimeStyles.None, out var dtPasta)
                                       && dtPasta >= dataRef.Value
                                       && Directory.GetFiles(d, $"{_cfg.DbName}_full_*.bak").Any();
                            })
                            .OrderByDescending(d => Path.GetFileName(d))
                            .FirstOrDefault();

                        if (candidato != null)
                        {
                            var nomeNovo = Path.GetFileName(candidato);
                            Logger.Info($"[Ciclo] Redirecionando para ciclo ativo posterior: {nomeNovo}");
                            pastaHoje = candidato;
                            _hoje     = nomeNovo.Substring(6); // remove prefixo "ciclo_"
                        }
                    }
                }
            }
            catch { }

            // Procura qualquer _full_*.bak já existente na pasta do ciclo
            var fullExistente = Directory.GetFiles(pastaHoje, $"{_cfg.DbName}_full_*.bak")
                                         .OrderByDescending(f => f)
                                         .FirstOrDefault();

            // Sem nenhum full → início de novo ciclo, MAS só executa FULL
            // se estiver no dia/hora correto para não gerar FULL fora do planejado
            if (fullExistente == null)
            {
                // Verifica se é dia de FULL configurado
                var ehDiaDeFull = _cfg.DiasFull != null &&
                                  _cfg.DiasFull.Any(d => d.Equals(_diaSemana, StringComparison.OrdinalIgnoreCase));

                // Verifica se já passou da HoraFull (com tolerância de 1 ciclo)
                var horaAtual   = DateTime.Now.TimeOfDay;
                var horaFull    = TimeSpan.TryParse(_cfg.HoraFull, out var hf) ? hf : new TimeSpan(1, 0, 0);
                var horaLimite  = horaFull.Add(TimeSpan.FromHours(_cfg.IntervalHoras));
                var ehHoraFull  = horaAtual >= horaFull && horaAtual < horaLimite;

                if (ehDiaDeFull && ehHoraFull)
                {
                    var fullNome = Path.Combine(pastaHoje, $"{_cfg.DbName}_full_{_hoje}.bak");
                    Logger.Info($"Dia e hora de FULL confirmados ({_diaSemana} {horaAtual:hh\\:mm}). Iniciando FULL...");
                    CriarNovoFull(pastaHoje, fullNome);
                }
                else
                {
                    // ── Bootstrap: primeira execução do sistema ───────────────────────
                    // A trava "aguardar janela de FULL" existe para proteger ciclos
                    // já em andamento. Se não há NENHUM FULL local (nem ciclo ativo
                    // nem ZIP de ciclo anterior), o sistema está rodando pela primeira
                    // vez — não há ciclo a proteger.
                    //
                    // EXCEÇÃO: se hoje É dia de FULL mas ainda não chegou a HoraFull,
                    // aguarda o horário planejado em vez de bootstrapar agora.
                    // Evita dois FULLs em sequência rápida:
                    //   Instalou Terça 18:00, FULL = Terça 20:00
                    //   Sem esta guarda: bootstrap às 18:00 + FULL planejado às 20:00 = 2 FULLs
                    //   Com esta guarda: aguarda às 18:00, FULL único às 20:00 = correto
                    if (!TemFullLocalEmQualquerLugar())
                    {
                        if (ehDiaDeFull && horaAtual < horaFull)
                        {
                            // Hoje É dia de FULL mas ainda não chegou a hora → aguarda
                            var minutosRestantes = (int)(horaFull - horaAtual).TotalMinutes;
                            Logger.Info($"[Bootstrap] Hoje é dia de FULL ({_diaSemana}). " +
                                        $"Aguardando {minutosRestantes}min até {_cfg.HoraFull} para o FULL planejado.");
                            _resumo = ResumoBackup.Alerta(
                                $"Bootstrap: aguardando FULL de hoje ({_cfg.HoraFull}) — {_cfg.DbName}");
                        }
                        else
                        {
                            // Não é dia de FULL, ou já passou da janela → bootstrap imediato
                            // Atualiza o ciclo para a data de hoje (não o dia lógico teórico)
                            pastaHoje = AtualizarCicloParaHoje(pastaHoje);
                            var fullBootstrap = Path.Combine(pastaHoje, $"{_cfg.DbName}_full_{_hoje}.bak");
                            Logger.Info("[Bootstrap] Nenhum FULL local detectado — primeira execução do sistema.");
                            Logger.Info($"[Bootstrap] Criando FULL inicial em ciclo_{_hoje} " +
                                        $"(dia agendado: {string.Join("/", _cfg.DiasFull ?? new())} {_cfg.HoraFull})...");
                            CriarNovoFull(pastaHoje, fullBootstrap);
                        }
                    }
                    else
                    {
                        // ── Garantia de continuidade — ciclo vazio, FULL em outro lugar ──
                        //
                        // O ciclo é autossuficiente: o FULL DEVE existir fisicamente na pasta
                        // ciclo_DDMMYYYY para que os incrementais deste ciclo sejam válidos.
                        // Um FULL em outra pasta (outro ciclo, outra máquina) NÃO pode servir
                        // de base — quebraria a cadeia de restauração do ciclo atual.
                        //
                        // Regra: se não há FULL na pasta do ciclo, verificar se o arquivo
                        // físico registrado no msdb existe E está nesta pasta. Se não →
                        // iniciar FULL imediatamente para garantir o ciclo.
                        //
                        // Única exceção: hoje É dia de FULL mas a hora ainda não chegou →
                        // aguarda para evitar dois FULLs no mesmo dia.
                        //
                        // Caso típico: DiasFull foi alterado (ex: Terça→Segunda). O ciclo
                        // ativo passa a ser a última Segunda, que nunca teve FULL → FULL agora.
                        var fullNomeCiclo = Path.Combine(pastaHoje, $"{_cfg.DbName}_full_{_hoje}.bak");

                        // Consulta msdb para verificar se o arquivo físico do FULL existe
                        // e se está nesta pasta do ciclo
                        BackupLsnInfo? fullMsdb = null;
                        try { fullMsdb = _sql.GetFullLsnInfo(); }
                        catch (Exception exFull) { Logger.Warn($"[Segurança] Não foi possível consultar msdb: {exFull.Message}"); }

                        // Verifica se o arquivo físico registrado no msdb existe na pasta do ciclo
                        var fullFisicoNoCiclo = fullMsdb != null
                            && !string.IsNullOrWhiteSpace(fullMsdb.Caminho)
                            && File.Exists(fullMsdb.Caminho)
                            && string.Equals(
                                Path.GetDirectoryName(Path.GetFullPath(fullMsdb.Caminho)),
                                Path.GetFullPath(pastaHoje),
                                StringComparison.OrdinalIgnoreCase);

                        if (fullFisicoNoCiclo)
                        {
                            // Arquivo físico existe na pasta do ciclo (não detectado antes por nome diferente)
                            // → pode gerar incremental normalmente
                            Logger.Info($"[Segurança] FULL físico encontrado na pasta do ciclo via msdb: {Path.GetFileName(fullMsdb!.Caminho)}");
                            CriarIncremental(pastaHoje);
                        }
                        else
                        {
                            // Sem FULL válido na pasta do ciclo → FULL de segurança
                            var motivo = fullMsdb == null
                                ? "sem FULL registrado no msdb"
                                : !File.Exists(fullMsdb.Caminho)
                                    ? $"FULL registrado no msdb não encontrado no disco ({Path.GetFileName(fullMsdb.Caminho)})"
                                    : $"FULL no msdb está fora da pasta do ciclo ({Path.GetFileName(fullMsdb.Caminho)})";

                            if (ehDiaDeFull && horaAtual < horaFull)
                            {
                                // Hoje é dia de FULL mas a hora não chegou → aguarda para evitar FULL duplo
                                var minRestantes = (int)(horaFull - horaAtual).TotalMinutes;
                                Logger.Info($"[Segurança] {motivo}.");
                                Logger.Info($"  Hoje é dia de FULL ({_diaSemana}) — aguardando {minRestantes}min até {_cfg.HoraFull} (evita FULL duplo).");
                                _resumo = ResumoBackup.Alerta(
                                    $"Segurança: aguardando FULL de hoje ({_cfg.HoraFull}) — {_cfg.DbName}");
                            }
                            else
                            {
                                // Inicia FULL de segurança imediatamente para restabelecer o ciclo.
                                // Atualiza o ciclo para a data de hoje (não o dia lógico teórico).
                                // Limpa .baks antigos ANTES de criar o FULL — equivalente ao
                                // "del /Q %PASTA_HOJE%\*" do BAT original.
                                pastaHoje = AtualizarCicloParaHoje(pastaHoje);
                                var fullSeguranca = Path.Combine(pastaHoje, $"{_cfg.DbName}_full_{_hoje}.bak");
                                Logger.Info($"[Segurança] {motivo} — iniciando FULL para restabelecer ciclo.");
                                Logger.Info($"  Ciclo : ciclo_{_hoje} | Banco: {_cfg.DbName}");
                                LimparBaksDaCiclo(pastaHoje);
                                var msgSeguranca =
                                    $"🔄 FULL de segurança iniciado — {_cfg.DbName}\n" +
                                    $"  Motivo  : {motivo}\n" +
                                    $"  Ciclo   : ciclo_{_hoje}\n" +
                                    $"  Ação    : ciclo restabelecido — incrementais liberados após conclusão";
                                _telegram?.EnviarAlerta(msgSeguranca);
                                _monitor?.EnviarAlerta(msgSeguranca, _estrategia, "FullSeguranca");
                                CriarNovoFull(pastaHoje, fullSeguranca);
                            }
                        }
                    }
                }
                return;
            }

            // Usa o full encontrado como referência do ciclo
            var fullHoje = fullExistente;

            // Compara com msdb para detectar FULL externo (quebra de ciclo)
            var infoMsdb  = _sql.GetUltimoBackupMsdb();
            var dataLocal = new FileInfo(fullHoje).LastWriteTime;

            // Sem registro msdb → gera incremental
            if (infoMsdb == null)
            {
                Logger.Info("Sem registro no msdb. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // Normaliza caminhos para evitar falso positivo
            var caminhoMsdb  = Path.GetFullPath(infoMsdb.Caminho).ToUpperInvariant();
            var caminhoLocal = Path.GetFullPath(fullHoje).ToUpperInvariant();

            Logger.Info($"msdb  → [{infoMsdb.Tipo}] {infoMsdb.DataFim:dd/MM/yyyy HH:mm} | {caminhoMsdb}");
            Logger.Info($"Local → {dataLocal:dd/MM/yyyy HH:mm} | {caminhoLocal}");

            // Msdb aponta pro mesmo arquivo → sincronizado → incremental
            if (caminhoMsdb == caminhoLocal)
            {
                Logger.Ok("msdb aponta para o arquivo local. Sincronizado. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // Diferencial externo → FULL local ainda é base → incremental
            if (infoMsdb.IsDiferencial)
            {
                Logger.Info("Backup externo é DIFERENCIAL. Base local ainda válida. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // LOG externo → comportamento NORMAL em modo FULL+LOG → incremental
            // LOG mais recente que FULL local NÃO é quebra de ciclo — é o funcionamento esperado
            if (infoMsdb.IsLog)
            {
                Logger.Info("Backup externo é LOG de transação — cadeia normal em modo FULL+LOG. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // msdb não é mais recente (com mesma tolerância de 5 min) → incremental
            if (infoMsdb.DataFim <= dataLocal.AddMinutes(5))
            {
                Logger.Ok("Local está atualizado. Gerando incremental.");
                CriarIncremental(pastaHoje);
                return;
            }

            // ── msdb tem FULL mais recente → QUEBRA DE CICLO ─────────────
            // Único cenário que interrompe o ciclo antes do próximo FULL planejado
            Logger.Alert("FULL externo mais recente detectado — QUEBRA DE CICLO!");
            Logger.Info($"SQL: {infoMsdb.DataFim:dd/MM/yyyy HH:mm} > Local: {dataLocal:dd/MM/yyyy HH:mm}");

            QuebrarCiclo(infoMsdb, pastaHoje, _hoje);
        }

        // ================================================================
        // QUEBRAR CICLO — chamado quando FULL externo é detectado no ciclo ATUAL
        //
        // Fluxo:
        //   1. Compacta a pasta atual como quebra_DDMMYYYY.zip
        //      (preserva o FULL + todos os incrementais do ciclo intactos e
        //       consistentes entre si — NÃO gera diferencial final pois o SQL
        //       Server já aponta para o FULL externo e qualquer diferencial
        //       gerado agora seria baseado nele, não no FULL do ciclo, tornando
        //       o arquivo irrestaurável junto com os demais do ZIP)
        //   2. Recria pasta limpa
        //   3. Sincroniza o FULL externo como nova base do ciclo
        //
        // NOTA: Após a quebra, o ciclo recomeça imediatamente com o FULL
        // externo como base. O próximo FULL planejado encerra este ciclo.
        // ================================================================
        private void QuebrarCiclo(BackupInfo infoMsdb, string pastaHoje, string diaHoje)
        {
            Logger.Sep();
            Logger.Info("╔══════════════════════════════════════════════════════╗");
            Logger.Info("║  QUEBRA DE CICLO — FULL externo detectado            ║");
            Logger.Info("╚══════════════════════════════════════════════════════╝");

            // ── PASSO 1: Marca e compacta o ciclo atual como quebrado ─────
            // Diferencial final NÃO é gerado aqui: o SQL Server já apontou
            // para o FULL externo, então qualquer diferencial seria baseado
            // nele e não no FULL do ciclo — arquivo inconsistente no ZIP.
            Logger.Info("Passo 1/3 — Marcando e compactando ciclo quebrado...");
            var marcador = Path.Combine(pastaHoje, "rotinaquebrada.txt");
            File.WriteAllText(marcador,
                $"FULL externo detectado em {DateTime.Now:dd/MM/yyyy HH:mm}\r\n" +
                $"msdb  : {infoMsdb.DataFim:dd/MM/yyyy HH:mm} | {infoMsdb.Caminho}\r\n" +
                $"Ciclo : {diaHoje}\r\n" +
                $"Acao  : ciclo compactado como quebra_{diaHoje}.zip\r\n" +
                $"Obs   : diferencial final nao gerado — SQL Server ja aponta para FULL externo.\r\n" +
                $"        Os arquivos deste ZIP (FULL + incrementais) sao restauraveis entre si.\r\n"
            );
            CompactarPastaDia(pastaHoje, diaHoje, quebra: true);
            Logger.Ok($"Ciclo compactado → quebra_{diaHoje}.zip");

            // ── PASSO 2: Determina data do novo ciclo e cria pasta ────────
            Logger.Info("Passo 2/3 — Determinando data/hora do novo ciclo...");

            // Usa a data/hora do FULL externo como nome do novo ciclo (rastreabilidade).
            // Se o arquivo não for encontrado no disco, usa o momento atual da execução.
            var arquivoFonte = EncontrarArquivoExterno(infoMsdb);
            var dtNovoCiclo  = arquivoFonte != null ? infoMsdb.DataFim : DateTime.Now;
            var novoId       = dtNovoCiclo.ToString("ddMMyyyy_HHmm");
            var novaPasta    = Path.Combine(_cfg.PastaBase, $"ciclo_{novoId}");

            Logger.Info($"Novo ciclo: ciclo_{novoId} " +
                        $"({(arquivoFonte != null ? $"data do FULL externo: {dtNovoCiclo:dd/MM/yyyy HH:mm}" : "arquivo não encontrado — FULL local, data atual")})");
            Directory.CreateDirectory(novaPasta);
            _hoje = novoId;

            // ── PASSO 3: Copia ou gera o FULL base do novo ciclo ──────────
            Logger.Info("Passo 3/3 — Sincronizando FULL externo como nova base...");
            var fullNovo = Path.Combine(novaPasta, $"{_cfg.DbName}_full_{novoId}.bak");
            SincronizarFullExterno(infoMsdb, arquivoFonte, novaPasta, fullNovo);

            _resumo = ResumoBackup.Alerta(
                $"Quebra de ciclo detectada — ciclo anterior compactado e novo ciclo iniciado | {_cfg.DbName}");

            Logger.Sep();
            Logger.Alert("Quebra de ciclo concluída. Novo ciclo iniciado com FULL externo.");
        }

        // ================================================================
        // VERIFICAR ESPAÇO ANTES DE COMPACTAR — garante que o ZIP caberá no disco
        // ================================================================
        private bool VerificarEspacoParaZip(string pastaCiclo)
        {
            try
            {
                var tamanhoMB = Directory.GetFiles(pastaCiclo, "*", SearchOption.AllDirectories)
                                         .Sum(f => new FileInfo(f).Length) / 1024m / 1024m;
                var (livreGB, _) = _sql.GetEspacoDisco(_cfg.PastaZip);
                // Taxa de compressão esperada:
                // Compressão nativa ativa (Enterprise/Standard/Express 2022+): BAK já é comprimido
                //   → ZIP quase não reduz mais → estimar 95% do tamanho original
                // Sem compressão nativa: BAK tem dados brutos → ZIP comprime bem → 60%
                var taxaZip      = _caps.BackupCompressionAtivada ? 0.95m : 0.60m;
                var necessarioGB = tamanhoMB / 1024m * taxaZip;

                Logger.Info($"[Zip] Pasta do ciclo: {tamanhoMB:F0} MB | Estimativa zip: {necessarioGB:F2} GB | Livre: {livreGB:F1} GB");

                if (livreGB < necessarioGB + (_cfg.EspacoMinimoGB > 0 ? _cfg.EspacoMinimoGB : 2))
                {
                    Logger.Warn($"[Zip] Espaço insuficiente para compactar — zip pode falhar.");
                    return false;
                }
                return true;
            }
            catch { return true; } // não bloqueia em caso de erro
        }

        // ================================================================
        // COMPACTAR CICLO NORMAL — com backup final antes de fechar
        //
        // Estratégia SIMPLE : gera DIFERENCIAL final (captura tudo desde o FULL)
        // Estratégia FULL   : gera LOG final (fecha a cadeia de LOG do ciclo)
        //
        // Isso garante que o ZIP contenha o estado mais recente do banco
        // antes de iniciar o novo ciclo.
        // ================================================================
        private void CompactarCicloNormal(string pasta, string data)
        {
            var stamp    = DateTime.Now.ToString("ddMMyy_HHmm");

            if (_estrategia == "Full")
            {
                // ── Estratégia FULL: fecha a cadeia de LOG ────────────────
                Logger.Info("Gerando LOG final para fechar cadeia antes de compactar ciclo anterior...");
                var logFinal = Path.Combine(pasta, $"{_cfg.DbName}_log_{stamp}.bak");
                try
                {
                    _sql.BackupLog(logFinal);
                    Logger.Ok($"LOG final gerado: {Path.GetFileName(logFinal)}");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"LOG final falhou (continuando compactação): {ex.Message}");
                }
            }
            else
            {
                // ── Estratégia SIMPLE: diferencial final (comportamento original) ──
                Logger.Info("Gerando diferencial final antes de compactar ciclo anterior...");
                var finalBak = Path.Combine(pasta, $"{_cfg.DbName}_final_{stamp}.bak");
                try
                {
                    _sql.BackupDiferencial(finalBak);
                    Logger.Ok($"Diferencial final: {Path.GetFileName(finalBak)}");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Diferencial final falhou (continuando): {ex.Message}");
                }
            }

            CompactarPastaDia(pasta, data);
        }

        // ================================================================
        // COMPACTAR CICLO QUEBRADO — dia ANTERIOR com quebra detectada
        //
        // Diferencial final NÃO é gerado: o SQL Server já apontou para o
        // FULL externo quando a quebra ocorreu. Um diferencial gerado agora
        // seria baseado no FULL externo, não no FULL deste ciclo, e ficaria
        // inconsistente dentro do ZIP. O ZIP contém apenas o que é seguro
        // e restaurável: o FULL original + os incrementais do ciclo.
        // ================================================================
        private void CompactarCicloQuebrado(string pasta, string data,
            BackupInfo infoMsdb, string fullRef, DateTime dataLocal)
        {
            Logger.Info("Compactando ciclo quebrado (sem diferencial final — SQL Server ja aponta para FULL externo)...");

            File.WriteAllText(Path.Combine(pasta, "rotinaquebrada.txt"),
                $"FULL externo detectado em {DateTime.Now:dd/MM/yyyy HH:mm}\r\n" +
                $"msdb  : {infoMsdb.DataFim:dd/MM/yyyy HH:mm} | {infoMsdb.Caminho}\r\n" +
                $"Local : {dataLocal:dd/MM/yyyy HH:mm} | {fullRef}\r\n" +
                $"Obs   : diferencial final nao gerado — SQL Server ja aponta para FULL externo.\r\n" +
                $"        Os arquivos deste ZIP (FULL + incrementais) sao restauraveis entre si.\r\n");

            CompactarPastaDia(pasta, data, quebra: true);
            Logger.Ok($"Ciclo quebrado compactado → quebra_{data}.zip");
        }

        // ================================================================
        // ENCONTRAR ARQUIVO EXTERNO — retorna caminho do .bak ou .zip
        // (null se não encontrado). Usado por QuebrarCiclo para determinar
        // a data do novo ciclo ANTES de criar a pasta.
        // ================================================================
        private static string? EncontrarArquivoExterno(BackupInfo info)
        {
            if (File.Exists(info.Caminho)) return info.Caminho;
            var zipPath = Path.ChangeExtension(info.Caminho, ".zip");
            if (File.Exists(zipPath)) return zipPath;
            return null;
        }

        // ================================================================
        // SINCRONIZAR FULL EXTERNO
        //
        // Recebe arquivoFonte já determinado por QuebrarCiclo (null = não encontrado).
        // Se .zip → extrai antes de copiar.
        // Se inválido por LSN/GUID → descarta cópia e gera FULL local.
        // ================================================================
        private void SincronizarFullExterno(BackupInfo info, string? arquivoFonte,
                                            string pastaHoje, string fullDestino)
        {
            Logger.Info($"Caminho registrado no msdb: {info.Caminho}");

            string? tempDir = null;

            // Se o fonte é um .zip, extrai para pasta temporária antes de copiar
            if (arquivoFonte != null &&
                string.Equals(Path.GetExtension(arquivoFonte), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                Logger.Info($".zip encontrado: {Path.GetFileName(arquivoFonte)}. Descompactando...");
                tempDir      = Path.Combine(Path.GetTempPath(), $"sqlbk_sync_{Guid.NewGuid():N}");
                arquivoFonte = ZipHelper.ExtrairBak(arquivoFonte, tempDir);
            }

            try
            {
                if (arquivoFonte == null)
                {
                    Logger.Warn("FULL externo não encontrado (.bak/.zip inexistentes).");
                    Logger.Info("Iniciando novo ciclo com FULL gerado localmente...");
                    try
                    {
                        CriarNovoFull(pastaHoje, fullDestino);
                        _resumo = ResumoBackup.Alerta(
                            $"Quebra de ciclo — FULL externo não localizado. " +
                            $"Novo FULL gerado localmente | {_cfg.DbName}");
                        Logger.Ok("Novo ciclo iniciado com FULL local.");
                    }
                    catch (Exception exFull)
                    {
                        _resumo = ResumoBackup.Erro(
                            $"Quebra de ciclo — falha ao gerar FULL: {exFull.Message}");
                        Logger.Error($"Falha crítica ao gerar FULL após quebra: {exFull.Message}");
                        Logger.Error("Pasta do ciclo está vazia. Verifique o SQL Server.");
                        _status.Erro(_resumo.Mensagem);
                    }
                    return;
                }

                Logger.Info($"Copiando FULL externo → {Path.GetFileName(fullDestino)}");
                File.Copy(arquivoFonte, fullDestino, overwrite: true);

                // Valida o arquivo copiado antes de aceitar como base do novo ciclo
                Logger.Info("Validando integridade do FULL externo copiado...");
                var (valido, msgLsn) = _sql.ValidarBaseIncremental(fullDestino);
                if (!valido)
                {
                    // Arquivo copiado está corrompido ou incompatível — descarta e gera FULL local
                    Logger.Warn($"FULL externo inválido após cópia: {msgLsn}");
                    Logger.Warn("Descartando FULL externo. Gerando novo FULL local como base segura...");
                    try { File.Delete(fullDestino); } catch { }
                    try
                    {
                        CriarNovoFull(pastaHoje, fullDestino);
                        _resumo = ResumoBackup.Alerta(
                            $"Quebra de ciclo — FULL externo inválido (LSN/GUID). " +
                            $"Novo FULL gerado localmente | {_cfg.DbName}");
                        Logger.Ok("Novo ciclo iniciado com FULL local (FULL externo era inválido).");
                    }
                    catch (Exception exFull)
                    {
                        _resumo = ResumoBackup.Erro(
                            $"Quebra de ciclo — FULL externo inválido e falha ao gerar FULL local: {exFull.Message}");
                        Logger.Error($"Falha crítica: {exFull.Message}");
                        _status.Erro(_resumo.Mensagem);
                    }
                    return;
                }

                Logger.Ok("FULL externo validado e sincronizado. Novo ciclo iniciado.");
                _resumo = ResumoBackup.Alerta(
                    $"Quebra de ciclo — FULL externo sincronizado. Novo ciclo iniciado | {_cfg.DbName}");
            }
            finally
            {
                if (tempDir != null && Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }

        // ================================================================
        // LIMPAR .BAKS ANTIGOS DO CICLO (antes do FULL de segurança)
        //
        // Equivalente ao "del /Q %PASTA_HOJE%\*" do BAT original.
        // Remove todos os .bak da pasta do ciclo para garantir que nenhum
        // incremental baseado em FULL de outro ciclo fique misturado com
        // o novo FULL de segurança.
        //
        // Não remove outros arquivos (estrategia.txt, rotinaquebrada.txt).
        // Falha silenciosa — nunca interrompe o backup.
        // ================================================================
        private void LimparBaksDaCiclo(string pasta)
        {
            try
            {
                var baks = Directory.GetFiles(pasta, "*.bak");
                if (baks.Length == 0) return;

                Logger.Info($"[Limpeza] Removendo {baks.Length} arquivo(s) .bak antigo(s) antes do FULL de segurança...");
                foreach (var bak in baks)
                {
                    try
                    {
                        File.Delete(bak);
                        Logger.Info($"[Limpeza] Removido: {Path.GetFileName(bak)}");
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn($"[Limpeza] Não foi possível remover {Path.GetFileName(bak)}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Limpeza] Falha ao listar pasta do ciclo (continuando): {ex.Message}");
            }
        }

        // ================================================================
        // CRIAR FULL / INCREMENTAL
        // ================================================================
        private void CriarNovoFull(string pasta, string destino)
        {
            // ── TRAVA-3 reforçada: verifica espaço antes de iniciar o FULL ──
            // O FULL é a operação mais pesada — sem espaço suficiente, corromperia
            // o arquivo e deixaria o banco sem backup válido.
            try
            {
                var driveInfo    = new DriveInfo(Path.GetPathRoot(pasta)!);
                var livreGB      = driveInfo.AvailableFreeSpace / 1_073_741_824m;
                var tamBancoGB   = _sql.GetTamanhoDbGB();
                var necessarioGB = tamBancoGB * 1.15m; // banco + 15% de margem
                if (livreGB < necessarioGB)
                {
                    var msg = $"[TRAVA-3] Espaço insuficiente para FULL: {livreGB:F1} GB livre < {necessarioGB:F1} GB necessário ({tamBancoGB:F1} GB banco + 15%).";
                    Logger.Error(msg);
                    _telegram?.EnviarAlerta($"🚨 FULL bloqueado — disco sem espaço\n  Livre: {livreGB:F1} GB | Necessário: {necessarioGB:F1} GB\n  Banco: {_cfg.DbName}");
                    _monitor?.EnviarAlerta(msg, _estrategia, "EspacoInsuficiente");
                    _resumo = ResumoBackup.Erro($"FULL bloqueado: espaço insuficiente ({livreGB:F1}/{necessarioGB:F1} GB) — {_cfg.DbName}");
                    return;
                }
            }
            catch { /* ignora erro de leitura — deixa tentar */ }

            Logger.Info($"BACKUP FULL → {destino}");
            _sql.BackupFull(destino);
            _resumo = ResumoBackup.Ok($"FULL concluído — {_cfg.DbName} | {Path.GetFileName(destino)}");

            // ── Shrink do log após o FULL (apenas modo SIMPLE) ────────
            // Momento ideal: logo após o FULL, o log está no menor tamanho
            // possível e não há risco de quebrar cadeia de LOG.
            if (_estrategia == "Simple")
                TentarShrinkLog();
        }

        // ================================================================
        // SHRINK DO LOG (modo SIMPLE — executado junto ao FULL)
        // ================================================================
        private void TentarShrinkLog()
        {
            // Threshold desativado
            if (_cfg.ThresholdLogPercent <= 0)
            {
                Logger.Info("[ShrinkLog] ThresholdLogPercent = 0 — verificação desativada.");
                return;
            }

            try
            {
                var dadosGB = _sql.GetTamanhoDbGB();
                var logGB   = _sql.GetTamanhoLogGB();
                var limiteGB = dadosGB * _cfg.ThresholdLogPercent / 100m;

                Logger.Info($"[ShrinkLog] Dados: {dadosGB:F3} GB | Log: {logGB:F3} GB | Limite: {limiteGB:F3} GB ({_cfg.ThresholdLogPercent}% dos dados)");

                if (logGB <= limiteGB)
                {
                    Logger.Info("[ShrinkLog] Log dentro do limite — nenhuma ação necessária.");
                    return;
                }

                // Log está grande — age
                Logger.Warn($"[ShrinkLog] Log {logGB:F3} GB > limite {limiteGB:F3} GB. Executando shrink...");

                var (antesGB, depoisGB, nomeLogico, erro) = _sql.ShrinkLog();

                if (erro != null)
                {
                    // Shrink falhou — alerta Telegram + API
                    var msgErro =
                        $"⚠️ Log grande — ShrinkFile falhou — {_cfg.DbName}\n" +
                        $"  Log antes : {antesGB:F3} GB\n" +
                        $"  Log depois: {depoisGB:F3} GB\n" +
                        $"  Dados     : {dadosGB:F3} GB\n" +
                        $"  Arquivo   : {nomeLogico}\n" +
                        $"  Erro      : {erro}\n" +
                        $"  Ação      : verificar manualmente (backup não foi afetado)";

                    Logger.Warn($"[ShrinkLog] {msgErro}");
                    _telegram?.EnviarAlerta(msgErro);
                    _monitor?.EnviarAlerta(msgErro, _estrategia, "ShrinkLogFalhou");
                }
                else
                {
                    var reducaoGB  = antesGB - depoisGB;
                    var msgOk =
                        $"✅ Shrink do log concluído — {_cfg.DbName}\n" +
                        $"  Log antes : {antesGB:F3} GB\n" +
                        $"  Log depois: {depoisGB:F3} GB\n" +
                        $"  Redução   : {reducaoGB:F3} GB\n" +
                        $"  Arquivo   : {nomeLogico}";

                    Logger.Ok($"[ShrinkLog] Redução: {antesGB:F3} → {depoisGB:F3} GB ({reducaoGB:F3} GB liberados).");
                    _telegram?.EnviarAlerta(msgOk);
                    _monitor?.EnviarAlerta(msgOk, _estrategia, "ShrinkLog");
                }
            }
            catch (Exception ex)
            {
                // Nunca interrompe o backup
                Logger.Warn($"[ShrinkLog] Falha na verificação (não crítico): {ex.Message}");
            }
        }

        // ================================================================
        // PRÓXIMA PARTE DO CICLO
        //
        // Conta arquivos _inc_ ou _log_ existentes na pasta e retorna
        // o próximo número formatado como p01, p02, p03...
        // Reinicia a cada ciclo (novo FULL = nova pasta = conta do zero).
        // ================================================================
        private string ProximaParte(string pasta, string prefixo)
        {
            // prefixo: "inc" ou "log"
            var existentes = Directory.GetFiles(pasta, $"{_cfg.DbName}_{prefixo}_p*.bak").Length;
            return $"p{(existentes + 1):D2}";
        }

        private void CriarIncremental(string pasta)
        {
            // ── Estratégia FULL → gera LOG de transação ───────────────
            // BackupLogTransacao valida a cadeia de LSN antes de gerar,
            // detecta LOGs externos e monitora crescimento acumulado.
            if (_estrategia == "Full")
            {
                BackupLogTransacao(pasta);
                return;
            }

            // ── Estratégia SIMPLE → DIFERENCIAL (comportamento original) ──

            // ── VALIDAÇÃO LSN ─────────────────────────────────────────
            // Garante 100% que o incremental (diferencial) aponta para o FULL local
            var fullExistente = Directory.GetFiles(pasta, $"{_cfg.DbName}_full_*.bak")
                                         .OrderByDescending(f => f)
                                         .FirstOrDefault();

            if (fullExistente != null)
            {
                var (valido, msg) = _sql.ValidarBaseIncremental(fullExistente);
                Logger.Info($"[LSN] {msg}");

                if (!valido)
                {
                    // LSN divergiu — não é seguro gerar incremental
                    // Tratamos como quebra de ciclo
                    Logger.Alert("[LSN] Base inválida detectada por LSN — iniciando quebra de ciclo!");
                    var infoMsdb = _sql.GetUltimoBackupMsdb();
                    if (infoMsdb != null && infoMsdb.IsFull)
                    {
                        QuebrarCiclo(infoMsdb, pasta, _hoje);
                    }
                    else
                    {
                        // Sem FULL no msdb — só gera FULL dentro da janela segura
                        Logger.Warn("[LSN] Nenhum FULL no msdb para quebrar ciclo. Verificando janela segura.");
                        if (DentroJanelaFull())
                        {
                            Logger.Info("[LSN] Dentro da janela segura. Gerando FULL local.");
                            var novoFull = Path.Combine(pasta, $"{_cfg.DbName}_full_{_hoje}.bak");
                            _sql.BackupFull(novoFull);
                            _resumo = ResumoBackup.Alerta(
                                $"LSN inválido — novo FULL gerado como base | {_cfg.DbName}");
                        }
                        else
                        {
                            var msgAdiado =
                                $"⏳ FULL de emergência adiado — LSN inválido, sem FULL no msdb — {_cfg.DbName}\n" +
                                $"  Janela : {_cfg.JanelaFullInicio ?? "HoraFull±1h"} → {_cfg.JanelaFullFim ?? "HoraFull+3h"}\n" +
                                $"  Ação   : FULL será gerado na próxima execução dentro da janela";
                            Logger.Warn($"[LSN] {msgAdiado}");
                            _telegram?.EnviarAlerta(msgAdiado);
                            _monitor?.EnviarAlerta(msgAdiado, _estrategia, "FullAdiado");
                            _resumo = ResumoBackup.Alerta(
                                $"LSN inválido — FULL adiado para janela segura | {_cfg.DbName}");
                        }
                    }
                    return;
                }
            }

            // ── GERA O DIFERENCIAL ────────────────────────────────────
            var stamp   = DateTime.Now.ToString("ddMMyy_HHmm");
            var parte   = ProximaParte(pasta, "inc");
            var destino = Path.Combine(pasta, $"{_cfg.DbName}_inc_{parte}_{stamp}.bak");
            Logger.Info($"BACKUP DIFERENCIAL → {Path.GetFileName(destino)}");
            _sql.BackupDiferencial(destino);
            _resumo = ResumoBackup.Ok($"Incremental concluído — {_cfg.DbName} | {Path.GetFileName(destino)}");
        }

        // ================================================================
        // BACKUP DE LOG DE TRANSAÇÃO (estratégia FULL)
        //
        // Padrão datacenter:
        //   1. Valida cadeia de LOG antes de gerar (detecta LOG externo)
        //   2. Gera LOG com CHECKSUM
        //   3. Verifica com RESTORE VERIFYONLY imediatamente
        //   4. Monitora crescimento acumulado dos LOGs no ciclo
        //   5. Alerta se LOGs do ciclo ultrapassarem AlertaLogsCicloGB
        // ================================================================
        private void BackupLogTransacao(string pasta)
        {
            // ── Passo 1: valida cadeia antes de gerar ─────────────────
            var (cadeiaOk, cadeiaMsg) = _sql.ValidarCadeiaLog(pasta);
            Logger.Info($"[CadeiaLog] {cadeiaMsg}");

            if (!cadeiaOk)
            {
                // LOG externo quebrou a cadeia — trata como quebra de ciclo
                Logger.Alert("[CadeiaLog] Cadeia de LOG quebrada por backup externo — iniciando quebra de ciclo!");
                var infoMsdb = _sql.GetUltimoBackupMsdb();
                var msgQuebra =
                    $"⚠️ Cadeia de LOG quebrada — {_cfg.DbName}\n" +
                    $"  Causa  : {cadeiaMsg}\n" +
                    $"  Ação   : ciclo atual compactado e novo ciclo iniciado";
                _telegram?.EnviarAlerta(msgQuebra);
                _monitor?.EnviarAlerta(msgQuebra, _estrategia, "CadeiaLogQuebrada");

                if (infoMsdb != null && infoMsdb.IsFull)
                    QuebrarCiclo(infoMsdb, pasta, _hoje);
                else
                {
                    // Sem FULL recente no msdb — precisa de FULL para reestabelecer cadeia
                    // MAS só executa dentro da janela segura para não travar produção
                    Logger.Warn("[CadeiaLog] Nenhum FULL no msdb — verificando janela segura antes de gerar FULL.");
                    if (DentroJanelaFull())
                    {
                        var novoFull = Path.Combine(pasta, $"{_cfg.DbName}_full_{_hoje}.bak");
                        Logger.Info("[CadeiaLog] Dentro da janela segura. Gerando FULL para reestabelecer cadeia.");
                        _sql.BackupFull(novoFull);
                        _resumo = ResumoBackup.Alerta(
                            $"Cadeia de LOG quebrada — novo FULL gerado para reestabelecer cadeia | {_cfg.DbName}");
                    }
                    else
                    {
                        // Fora da janela: registra e aguarda próxima execução na janela
                        var msgAdiado =
                            $"⏳ FULL de emergência adiado — cadeia de LOG quebrada, sem FULL no msdb — {_cfg.DbName}\n" +
                            $"  Motivo : cadeia de LOG quebrada por backup externo, sem FULL recente no msdb\n" +
                            $"  Janela : {_cfg.JanelaFullInicio ?? "HoraFull±1h"} → {_cfg.JanelaFullFim ?? "HoraFull+3h"}\n" +
                            $"  Ação   : FULL será gerado na próxima execução dentro da janela\n" +
                            $"  Risco  : LOGs deste ciclo não serão gerados até o novo FULL";
                        Logger.Warn($"[CadeiaLog] {msgAdiado}");
                        _telegram?.EnviarAlerta(msgAdiado);
                        _monitor?.EnviarAlerta(msgAdiado, _estrategia, "FullAdiado");
                        _resumo = ResumoBackup.Alerta(
                            $"Cadeia de LOG quebrada — FULL adiado para janela segura | {_cfg.DbName}");
                    }
                }
                return;
            }

            // ── Passo 2 e 3: gera LOG (CHECKSUM + VERIFYONLY dentro do SqlHelper) ──
            var stamp   = DateTime.Now.ToString("ddMMyy_HHmm");
            var parte   = ProximaParte(pasta, "log");
            var arquivo = $"{_cfg.DbName}_log_{parte}_{stamp}.bak";
            var destino = Path.Combine(pasta, arquivo);

            Logger.Info($"BACKUP LOG → {arquivo}");
            _sql.BackupLog(destino);

            // ── Passo 4 e 5: monitora crescimento acumulado do ciclo ──
            MonitorarCrescimentoLogs(pasta);

            _resumo = ResumoBackup.Ok($"Log concluído — {_cfg.DbName} | {arquivo}");
        }

        // ================================================================
        // MONITORAR CRESCIMENTO DOS LOGs NO CICLO (modo FULL)
        // Alerta se o total de LOGs acumulados ultrapassar AlertaLogsCicloGB.
        // ================================================================
        private void MonitorarCrescimentoLogs(string pasta)
        {
            if (_cfg.AlertaLogsCicloGB <= 0) return;

            try
            {
                var totalGB = _sql.GetTamanhoLogsCicloGB(pasta);
                Logger.Info($"[MonitorLog] LOGs acumulados no ciclo: {totalGB:F3} GB (limite: {_cfg.AlertaLogsCicloGB} GB)");

                if (totalGB >= _cfg.AlertaLogsCicloGB)
                {
                    var msgAlerta =
                        $"⚠️ LOGs do ciclo em crescimento — {_cfg.DbName}\n" +
                        $"  Total no ciclo : {totalGB:F3} GB\n" +
                        $"  Limite config  : {_cfg.AlertaLogsCicloGB} GB\n" +
                        $"  Ciclo          : {_hoje}\n" +
                        $"  Ação sugerida  : antecipar próximo FULL ou aumentar AlertaLogsCicloGB\n" +
                        $"  Obs            : LOGs são removidos automaticamente quando o ciclo é compactado";
                    Logger.Warn($"[MonitorLog] {msgAlerta}");
                    _telegram?.EnviarAlerta(msgAlerta);
                    _monitor?.EnviarAlerta(msgAlerta, _estrategia, "LogsCicloGrandes");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[MonitorLog] Falha ao monitorar crescimento (não crítico): {ex.Message}");
            }
        }

        // ================================================================
        // MANUTENÇÃO INTELIGENTE — estado pendente (arquivo JSON local)
        //
        // O motor grava manutencao_pendente.json quando a manutenção deveria
        // rodar mas o servidor está ocupado. Nas próximas execuções o motor
        // retoma a tentativa até MaxHorasAguardarManutencao, depois força.
        // ================================================================
        private string PendentePath => Path.Combine(_cfg.PastaBase, "manutencao_pendente.json");

        private DateTime? LerPendente(string tipo)
        {
            try
            {
                if (!File.Exists(PendentePath)) return null;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PendentePath));
                var key = $"{tipo}PendenteSince";
                if (!doc.RootElement.TryGetProperty(key, out var prop) ||
                    prop.ValueKind == System.Text.Json.JsonValueKind.Null) return null;
                return DateTime.TryParse(prop.GetString(), out var dt) ? dt : null;
            }
            catch { return null; }
        }

        private void GravarPendente(string tipo, DateTime? since)
        {
            try
            {
                var dbcc    = tipo == "Dbcc"    ? since : LerPendente("Dbcc");
                var indices = tipo == "Indices" ? since : LerPendente("Indices");
                var json = $"{{\"DbccPendenteSince\":{(dbcc.HasValue    ? $"\"{dbcc.Value:s}\"" : "null")}," +
                           $"\"IndicesPendenteSince\":{(indices.HasValue ? $"\"{indices.Value:s}\"" : "null")}}}";
                Directory.CreateDirectory(_cfg.PastaBase);
                File.WriteAllText(PendentePath, json);
            }
            catch { }
        }

        // Verifica carga atual do servidor antes de rodar manutenção.
        // Retorna true se pode executar, false se deve adiar.
        private bool VerificarCargaParaManutencao(string tipo)
        {
            var limConn  = _cfg.LimiteConexoesManutencao;
            var limCpu   = _cfg.LimiteCpuManutencao;
            var maxHoras = _cfg.MaxHorasAguardarManutencao;

            var pendenteSince = LerPendente(tipo);

            // Força execução após tempo máximo de espera
            if (pendenteSince.HasValue && maxHoras > 0 &&
                (DateTime.Now - pendenteSince.Value).TotalHours >= maxHoras)
            {
                Logger.Warn($"[Manutenção] {tipo}: aguardando há {(DateTime.Now - pendenteSince.Value).TotalHours:F1}h " +
                            $"(máx {maxHoras}h) — executando mesmo com servidor ocupado.");
                GravarPendente(tipo, null);
                return true;
            }

            // Mede carga atual
            var conexoes = _sql.GetConexoesAtivas();
            var cpu      = _sql.GetCpuUsoPercent();

            bool cargaOk = (limConn <= 0 || conexoes <= limConn) &&
                           (limCpu  <= 0 || cpu      <= limCpu);

            if (cargaOk)
            {
                if (pendenteSince.HasValue)
                    Logger.Info($"[Manutenção] {tipo}: janela livre após " +
                                $"{(DateTime.Now - pendenteSince.Value).TotalHours:F1}h de espera " +
                                $"({conexoes} conexões, CPU {cpu}%). Executando.");
                else
                    Logger.Info($"[Manutenção] {tipo}: carga OK ({conexoes} conexões, CPU {cpu}%). Executando.");

                GravarPendente(tipo, null);
                return true;
            }

            // Carga alta — adia
            if (!pendenteSince.HasValue)
            {
                Logger.Warn($"[Manutenção] {tipo}: servidor ocupado ({conexoes} conexões, CPU {cpu}%) — " +
                            $"aguardando janela livre (forçará em {maxHoras}h).");
                GravarPendente(tipo, DateTime.Now);
            }
            else
            {
                Logger.Info($"[Manutenção] {tipo}: ainda ocupado ({conexoes} conexões, CPU {cpu}%) — " +
                            $"aguardando há {(DateTime.Now - pendenteSince.Value).TotalHours:F1}h.");
            }
            return false;
        }

        // ================================================================
        // DBCC — Tradicional (hora exata) ou Inteligente (verifica carga)
        // ================================================================
        private bool DeveRodarDbcc()
        {
            if (string.IsNullOrEmpty(_cfg.DiaSemanaDbcc)) return false;
            if (!TimeSpan.TryParse(_cfg.HoraDbcc, out var h)) return false;

            if (!_cfg.ManutencaoInteligente)
            {
                // Modo Tradicional: janela fixa (comportamento clássico)
                var agora = DateTime.Now.TimeOfDay;
                return _diaSemana == _cfg.DiaSemanaDbcc &&
                       agora >= h && agora < h.Add(TimeSpan.FromHours(_cfg.IntervalHoras));
            }

            // Modo Inteligente: verifica carga + estado pendente
            var pendenteSince = LerPendente("Dbcc");
            if (!pendenteSince.HasValue)
            {
                if (_diaSemana != _cfg.DiaSemanaDbcc) return false;
                if (DateTime.Now.TimeOfDay < h) return false;
            }
            return VerificarCargaParaManutencao("Dbcc");
        }

        // ================================================================
        // VERIFICAÇÃO DE ESPAÇO EM DISCO — padrão datacenter
        //
        // Roda ANTES de qualquer backup. Dois níveis:
        //   1. EspacoMinimoGB  → aborta o backup (evita corrupção por disco cheio)
        //   2. AlertaEspacoLivreGB → alerta mas não aborta
        // ================================================================
        private bool VerificarEspacoDisco()
        {
            if (_cfg.EspacoMinimoGB <= 0 && _cfg.AlertaEspacoLivreGB <= 0)
                return true;

            try
            {
                var (livreGB, totalGB) = _sql.GetEspacoDisco(_cfg.PastaBase);
                var percentLivre = totalGB > 0 ? (livreGB / totalGB * 100m) : 0m;
                Logger.Info($"[Disco] Livre: {livreGB:F1} GB / {totalGB:F1} GB ({percentLivre:F1}%) — PastaBase: {_cfg.PastaBase}");

                // Nível 1: espaço mínimo absoluto — aborta
                if (_cfg.EspacoMinimoGB > 0 && livreGB < _cfg.EspacoMinimoGB)
                {
                    var msg =
                        $"❌ Espaço insuficiente — backup ABORTADO — {_cfg.DbName}\n" +
                        $"  Livre  : {livreGB:F1} GB\n" +
                        $"  Mínimo : {_cfg.EspacoMinimoGB} GB\n" +
                        $"  Total  : {totalGB:F1} GB\n" +
                        $"  Ação   : libere espaço no disco antes da próxima execução";
                    Logger.Error($"[Disco] {msg}");
                    _telegram?.EnviarErro(msg);
                    _monitor?.EnviarErro(msg, _estrategia, "DiscoInsuficiente");
                    _resumo = ResumoBackup.Erro($"Disco insuficiente ({livreGB:F1} GB livre, mínimo {_cfg.EspacoMinimoGB} GB) — backup abortado | {_cfg.DbName}");
                    _status.Erro(_resumo.Mensagem);
                    return false;
                }

                // Nível 2: alerta preventivo — não aborta
                if (_cfg.AlertaEspacoLivreGB > 0 && livreGB < _cfg.AlertaEspacoLivreGB)
                {
                    var msg =
                        $"⚠️ Espaço em disco baixo — {_cfg.DbName}\n" +
                        $"  Livre  : {livreGB:F1} GB\n" +
                        $"  Alerta : {_cfg.AlertaEspacoLivreGB} GB\n" +
                        $"  Total  : {totalGB:F1} GB ({percentLivre:F1}% livre)\n" +
                        $"  Ação   : monitore o disco — backup prosseguindo";
                    Logger.Warn($"[Disco] {msg}");
                    _telegram?.EnviarAlerta(msg);
                    _monitor?.EnviarAlerta(msg, _estrategia, "DiscoAlerta");
                }

                return true;
            }
            catch (Exception ex)
            {
                // Falha na verificação não aborta o backup
                Logger.Warn($"[Disco] Falha ao verificar espaço (não crítico): {ex.Message}");
                return true;
            }
        }

        // Retorna (Ok, Resumo) — o resumo é um texto detalhado da execução do
        // DBCC CHECKDB (duração + opções usadas), enviado ao monitor para que
        // o operador veja o resultado real diretamente no dashboard, não só
        // a frase genérica "banco íntegro" de antes.
        private (bool Ok, string Resumo) VerificarIntegridade()
        {
            Logger.Sep();
            Logger.Info($"DBCC CHECKDB — {_cfg.DbName}");
            var inicio = DateTime.Now;
            bool ok = _sql.CheckDbIntegrity();
            var duracao = DateTime.Now - inicio;
            var duracaoTxt = duracao.TotalMinutes >= 1 ? $"{duracao.TotalMinutes:F1} min" : $"{duracao.TotalSeconds:F0} seg";

            string resumo;
            if (ok)
            {
                Logger.Ok("Banco ÍNTEGRO.");
                resumo = $"DBCC CHECKDB concluído em {duracaoTxt} — banco ÍNTEGRO [{_cfg.DbName}]\n" +
                         $"  Comando   : DBCC CHECKDB ('{_cfg.DbName}') WITH NO_INFOMSGS, ALL_ERRORMSGS, EXTENDED_LOGICAL_CHECKS\n" +
                         $"  Resultado : nenhum erro de integridade encontrado";
            }
            else
            {
                Logger.Alert("BANCO CORROMPIDO!");
                var pastaHoje = Path.Combine(_cfg.PastaBase, $"ciclo_{_hoje}");
                var fullHoje  = Path.Combine(pastaHoje, $"{_cfg.DbName}_full_{_hoje}.bak");
                if (File.Exists(fullHoje))
                    File.AppendAllText(Path.Combine(pastaHoje, "banco_em_corrupcao.txt"),
                        $"{DateTime.Now:dd/MM/yyyy HH:mm} — corrupção detectada.\r\n");
                else
                    File.AppendAllText(Path.Combine(_cfg.PastaBase, "BANCO_COM_FALHAS.txt"),
                        $"{DateTime.Now:dd/MM/yyyy HH:mm} — corrupção sem ciclo ativo.\r\n");

                resumo = $"DBCC CHECKDB detectou corrupção em [{_cfg.DbName}] (verificação levou {duracaoTxt})";
            }
            return (ok, resumo);
        }

        // ================================================================
        // ROTINA DE CORRUPÇÃO — copia ZIPs recentes para backup_salvo
        // ================================================================
        private void RotinaCorrupcao()
        {
            Logger.Sep();
            Logger.Info($"Copiando até {_cfg.MaxCopias} ZIPs para backup_salvo\\...");
            Directory.CreateDirectory(_cfg.PastaDestino);
            int n = 0;

            if (!Directory.Exists(_cfg.PastaZip)) return;

            var base2 = DateTime.ParseExact(_hoje, "ddMMyyyy", null);
            for (int i = 0; i < _cfg.MaxDiasBusca && n < _cfg.MaxCopias; i++)
            {
                var data = base2.AddDays(-i).ToString("ddMMyyyy");
                var zip  = Path.Combine(_cfg.PastaZip, $"{data}.zip");
                if (!File.Exists(zip)) continue;

                File.Copy(zip, Path.Combine(_cfg.PastaDestino, $"{data}.zip"), overwrite: true);
                n++;
                Logger.Ok($"Copiado ({n}/{_cfg.MaxCopias}): {data}.zip");
            }
            Logger.Info($"Corrupção tratada. {n} arquivo(s) copiado(s).");
        }

        // ================================================================
        // ÍNDICES — Tradicional (hora exata) ou Inteligente (verifica carga)
        // ================================================================
        private bool DeveRodarIndices()
        {
            if (string.IsNullOrEmpty(_cfg.DiaSemanaIndices)) return false;
            if (!TimeSpan.TryParse(_cfg.HoraIndices, out var h)) return false;

            if (!_cfg.ManutencaoInteligente)
            {
                // Modo Tradicional: janela fixa (comportamento clássico)
                var agora = DateTime.Now.TimeOfDay;
                return _diaSemana == _cfg.DiaSemanaIndices &&
                       agora >= h && agora < h.Add(TimeSpan.FromHours(_cfg.IntervalHoras));
            }

            // Modo Inteligente: verifica carga + estado pendente
            var pendenteSince = LerPendente("Indices");
            if (!pendenteSince.HasValue)
            {
                if (_diaSemana != _cfg.DiaSemanaIndices) return false;
                if (DateTime.Now.TimeOfDay < h) return false;
            }
            return VerificarCargaParaManutencao("Indices");
        }

        // ================================================================
        // REORGANIZAÇÃO DE ÍNDICES — INTELIGENTE (v2)
        //
        // Estratégia adaptativa por edição:
        //
        //   Express / Standard:
        //     REORGANIZE → sempre online, roda se conexões ≤ MaxConexoesParaReorganize
        //     REBUILD    → bloqueia tabela, só executa se:
        //                  conexões ≤ MaxConexoesParaRebuild AND
        //                  queries ativas = 0 AND CPU ≤ MaxCpuParaIndices%
        //                  Se condição não atendida → tenta até TentativasIndices vezes
        //                  (aguarda 5 min entre tentativas) antes de adiar para REORGANIZE
        //
        //   Enterprise:
        //     REBUILD com ONLINE=ON — não bloqueia, ignora limites de conexão/CPU
        //     REORGANIZE para fragmentação < ThresholdRebuild
        //
        // Resultado: máximo aproveitamento em qualquer edição, sem impacto
        // em produção e sem depender de um horário fixo configurado.
        // ================================================================
        private string ReorganizarIndices()
        {
            Logger.Sep();

            // ── Detecta edição uma vez ────────────────────────────────
            var edicao      = _sql.GetEdicaoSqlServer();
            var isEnterprise = edicao.Contains("Enterprise", StringComparison.OrdinalIgnoreCase) ||
                               edicao.Contains("Developer",  StringComparison.OrdinalIgnoreCase);
            var isExpress    = edicao.Contains("Express",    StringComparison.OrdinalIgnoreCase);

            Logger.Info($"Reorganização de índices — Edição: {edicao}");
            Logger.Info($"Thresholds — Mín: {_cfg.ThresholdFragmentacao}% | Rebuild: {_cfg.ThresholdRebuild}% | " +
                        $"MaxConexReorganize: {_cfg.MaxConexoesParaReorganize} | " +
                        $"MaxConexRebuild: {_cfg.MaxConexoesParaRebuild} | " +
                        $"MaxCPU: {_cfg.MaxCpuParaIndices}%");

            // Acumula cada ação tomada (índice + operação + resultado), no MESMO
            // nível de detalhe do log local, para compor o resumo enviado ao
            // monitor — exibido no painel expansível do histórico do dashboard.
            var acoes = new List<string>();

            // ── Coleta fragmentação — leve, não bloqueia ──────────────
            var sqlFrag = $@"
                SELECT
                    OBJECT_SCHEMA_NAME(ips.object_id) AS schema_name,
                    OBJECT_NAME(ips.object_id)        AS table_name,
                    i.name                            AS index_name,
                    ips.avg_fragmentation_in_percent,
                    ips.page_count
                FROM sys.dm_db_index_physical_stats(DB_ID('{_cfg.DbName}'), NULL, NULL, NULL, 'LIMITED') ips
                INNER JOIN sys.indexes i ON ips.object_id = i.object_id AND ips.index_id = i.index_id
                WHERE ips.index_id > 0
                  AND ips.page_count > 8
                  AND ips.avg_fragmentation_in_percent >= {_cfg.ThresholdFragmentacao}
                ORDER BY ips.avg_fragmentation_in_percent DESC";

            var indices = new List<(string Schema, string Tabela, string Indice, double Frag, long Paginas)>();
            using (var conn = new Microsoft.Data.SqlClient.SqlConnection(_cfg.ConnectionString))
            {
                conn.Open();
                using var cmd = new Microsoft.Data.SqlClient.SqlCommand(sqlFrag, conn) { CommandTimeout = 300 };
                using var r   = cmd.ExecuteReader();
                while (r.Read())
                    indices.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetDouble(3), r.GetInt64(4)));
            }

            if (indices.Count == 0)
            {
                Logger.Ok($"Nenhum índice com fragmentação ≥ {_cfg.ThresholdFragmentacao}% (mín 8 páginas).");
                return $"Reorganização de índices — [{_cfg.DbName}] — Edição: {edicao}\n" +
                       $"  Resultado : nenhum índice com fragmentação ≥ {_cfg.ThresholdFragmentacao}% (mín. 8 páginas) — nada a fazer";
            }

            Logger.Info($"{indices.Count} índice(s) a tratar.");

            // ── Separa os que precisam de REBUILD dos que precisam de REORGANIZE ──
            var paraRebuild    = indices.Where(x => x.Frag >= _cfg.ThresholdRebuild).ToList();
            var paraReorganize = indices.Where(x => x.Frag <  _cfg.ThresholdRebuild).ToList();

            Logger.Info($"  REBUILD necessário: {paraRebuild.Count} | REORGANIZE: {paraReorganize.Count}");

            using var connOp = new Microsoft.Data.SqlClient.SqlConnection(_cfg.ConnectionString);
            connOp.Open();

            // ── REORGANIZE — sempre online, executa se dentro do limite de conexões ──
            if (paraReorganize.Count > 0)
            {
                var conexoes = _sql.GetConexoesAtivas();
                if (conexoes <= _cfg.MaxConexoesParaReorganize)
                {
                    Logger.Info($"Executando REORGANIZE ({conexoes} conexão(ões) ativa(s))...");
                    foreach (var (schema, tabela, indice, frag, pags) in paraReorganize)
                    {
                        Logger.Info($"  [{frag:F1}%] [{schema}].[{tabela}].[{indice}] ({pags} págs) → REORGANIZE");
                        try
                        {
                            new Microsoft.Data.SqlClient.SqlCommand(
                                $"ALTER INDEX [{indice}] ON [{_cfg.DbName}].[{schema}].[{tabela}] REORGANIZE",
                                connOp) { CommandTimeout = 3600 }.ExecuteNonQuery();
                            Logger.Ok($"  ✔ REORGANIZE concluído.");
                            acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REORGANIZE ✔");
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn($"  ⚠ REORGANIZE falhou: {ex.Message}");
                            acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REORGANIZE ✘ falhou: {ex.Message}");
                        }
                    }
                }
                else
                {
                    Logger.Warn($"REORGANIZE adiado — {conexoes} conexão(ões) ativa(s) > limite {_cfg.MaxConexoesParaReorganize}.");
                    acoes.Add($"REORGANIZE adiado para {paraReorganize.Count} índice(s) — {conexoes} conexão(ões) ativa(s) > limite de {_cfg.MaxConexoesParaReorganize}");
                }
            }

            // ── REBUILD — estratégia depende da edição ────────────────
            if (paraRebuild.Count == 0)
            {
                Logger.Ok("Reorganização concluída.");
                return MontarResumoIndices(edicao, indices.Count, paraRebuild.Count, paraReorganize.Count, acoes);
            }

            if (isEnterprise)
            {
                // Enterprise: ONLINE=ON — não bloqueia, ignora limites
                Logger.Info($"Enterprise detectado — REBUILD ONLINE=ON (sem bloqueio de tabela).");
                foreach (var (schema, tabela, indice, frag, pags) in paraRebuild)
                {
                    Logger.Info($"  [{frag:F1}%] [{schema}].[{tabela}].[{indice}] ({pags} págs) → REBUILD ONLINE");
                    try
                    {
                        new Microsoft.Data.SqlClient.SqlCommand(
                            $"ALTER INDEX [{indice}] ON [{_cfg.DbName}].[{schema}].[{tabela}] REBUILD WITH (ONLINE = ON)",
                            connOp) { CommandTimeout = 3600 }.ExecuteNonQuery();
                        Logger.Ok($"  ✔ REBUILD ONLINE concluído.");
                        acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REBUILD ONLINE ✔");
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn($"  ⚠ REBUILD ONLINE falhou: {ex.Message}");
                        acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REBUILD ONLINE ✘ falhou: {ex.Message}");
                    }
                }
            }
            else
            {
                // Express / Standard: REBUILD bloqueia — aguarda janela livre
                Logger.Info($"{(isExpress ? "Express" : "Standard")} detectado — REBUILD aguarda momento livre...");

                bool janelaEncontrada = false;
                for (int tentativa = 1; tentativa <= _cfg.TentativasIndices; tentativa++)
                {
                    var conexoes = _sql.GetConexoesAtivas();
                    var queries  = _sql.GetQueriesAtivas();
                    var cpu      = _sql.GetCpuUsoPercent();

                    Logger.Info($"  Tentativa {tentativa}/{_cfg.TentativasIndices} — " +
                                $"Conexões: {conexoes} (máx {_cfg.MaxConexoesParaRebuild}) | " +
                                $"Queries: {queries} (máx 0) | " +
                                $"CPU: {cpu}% (máx {_cfg.MaxCpuParaIndices}%)");

                    bool livre = conexoes <= _cfg.MaxConexoesParaRebuild &&
                                 queries  == 0 &&
                                 cpu      <= _cfg.MaxCpuParaIndices;

                    if (livre)
                    {
                        janelaEncontrada = true;
                        Logger.Ok($"  Janela livre encontrada! Iniciando REBUILD...");

                        foreach (var (schema, tabela, indice, frag, pags) in paraRebuild)
                        {
                            // Re-verifica antes de cada REBUILD (sessão pode ter entrado)
                            var conexoesAtual = _sql.GetConexoesAtivas();
                            if (conexoesAtual > _cfg.MaxConexoesParaRebuild)
                            {
                                Logger.Warn($"  Conexão detectada ({conexoesAtual}) — pausando REBUILD. Retoma na próxima janela.");
                                acoes.Add($"REBUILD pausado — conexão detectada ({conexoesAtual} > limite {_cfg.MaxConexoesParaRebuild}) — retomado na próxima execução do dia de índices");
                                break;
                            }

                            Logger.Info($"  [{frag:F1}%] [{schema}].[{tabela}].[{indice}] ({pags} págs) → REBUILD");
                            try
                            {
                                new Microsoft.Data.SqlClient.SqlCommand(
                                    $"ALTER INDEX [{indice}] ON [{_cfg.DbName}].[{schema}].[{tabela}] REBUILD",
                                    connOp) { CommandTimeout = 3600 }.ExecuteNonQuery();
                                Logger.Ok($"  ✔ REBUILD concluído.");
                                acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REBUILD ✔");
                            }
                            catch (Exception ex)
                            {
                                Logger.Warn($"  ⚠ REBUILD falhou: {ex.Message}");
                                acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REBUILD ✘ falhou: {ex.Message}");
                            }
                        }
                        break;
                    }

                    if (tentativa < _cfg.TentativasIndices)
                    {
                        Logger.Info($"  Sistema ocupado — aguardando 5 min para nova tentativa...");
                        Thread.Sleep(TimeSpan.FromMinutes(5));
                    }
                }

                if (!janelaEncontrada)
                {
                    // Nunca encontrou janela → REORGANIZE como fallback nos índices pendentes de REBUILD
                    Logger.Warn($"Janela livre não encontrada após {_cfg.TentativasIndices} tentativa(s).");
                    Logger.Info($"Executando REORGANIZE como fallback nos {paraRebuild.Count} índice(s) pendentes...");

                    foreach (var (schema, tabela, indice, frag, pags) in paraRebuild)
                    {
                        Logger.Info($"  [{frag:F1}%] [{schema}].[{tabela}].[{indice}] → REORGANIZE (fallback)");
                        try
                        {
                            new Microsoft.Data.SqlClient.SqlCommand(
                                $"ALTER INDEX [{indice}] ON [{_cfg.DbName}].[{schema}].[{tabela}] REORGANIZE",
                                connOp) { CommandTimeout = 3600 }.ExecuteNonQuery();
                            Logger.Ok($"  ✔ REORGANIZE fallback concluído.");
                            acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REORGANIZE (fallback de REBUILD) ✔");
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn($"  ⚠ REORGANIZE fallback falhou: {ex.Message}");
                            acoes.Add($"[{schema}].[{tabela}].[{indice}] — {frag:F1}% frag ({pags} págs) → REORGANIZE (fallback de REBUILD) ✘ falhou: {ex.Message}");
                        }
                    }

                    var msgAdiado =
                        $"⚠️ REBUILD adiado — sistema ocupado — {_cfg.DbName}\n" +
                        $"  Índices pendentes : {paraRebuild.Count}\n" +
                        $"  Tentativas        : {_cfg.TentativasIndices} (intervalo 5 min cada)\n" +
                        $"  Fallback          : REORGANIZE aplicado em todos\n" +
                        $"  REBUILD será retentado na próxima execução do dia de índices";
                    _telegram?.EnviarAlerta(msgAdiado, "RebuildAdiado");
                }
            }

            Logger.Ok("Reorganização concluída.");
            return MontarResumoIndices(edicao, indices.Count, paraRebuild.Count, paraReorganize.Count, acoes);
        }

        // Monta o texto detalhado enviado ao monitor (campo Status / TipoOperacao=IndicesOk),
        // exibido no painel expansível do histórico do dashboard — mesmo nível de detalhe
        // (índice, fragmentação, operação aplicada e resultado) que hoje só existe no log
        // local do servidor. Limitado a LIMITE itens para não gerar payloads excessivos.
        private string MontarResumoIndices(string edicao, int total, int qtdRebuild, int qtdReorganize, List<string> acoes)
        {
            const int LIMITE = 40;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Reorganização de índices concluída — [{_cfg.DbName}] — Edição: {edicao}");
            sb.AppendLine($"  Índices tratados : {total} ({qtdRebuild} REBUILD | {qtdReorganize} REORGANIZE)");
            foreach (var a in acoes.Take(LIMITE))
                sb.AppendLine($"  • {a}");
            if (acoes.Count > LIMITE)
                sb.AppendLine($"  ... e mais {acoes.Count - LIMITE} ação(ões) — ver log local para detalhes completos");
            return sb.ToString().TrimEnd();
        }
    }

    // ================================================================
    // RESUMO DO BACKUP — retornado ao Program.cs para o tray icon
    // ================================================================
    public record ResumoBackup(string Mensagem, bool TemErro = false, bool TemAlerta = false)
    {
        public static ResumoBackup Ok(string msg)     => new(msg);
        public static ResumoBackup Erro(string msg)   => new(msg, TemErro: true);
        public static ResumoBackup Alerta(string msg) => new(msg, TemAlerta: true);
    }
}