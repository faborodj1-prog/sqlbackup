using System.Text;
using Microsoft.Data.SqlClient;

namespace SqlBackup
{
    /// <summary>
    /// Ao final de cada execucao envia:
    ///   1. Mensagem formatada para o Telegram Bot
    ///   2. Evento JSON para a API do Monitor (Render.com)  ← novo
    /// Falha silenciosa em ambos — nunca interrompe o backup.
    /// </summary>
    public class TelegramClient
    {
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

        private readonly BackupConfig _cfg;
        private readonly string       _ciclo;
        private readonly DateTime     _proximaExecucao;

        private const string SQL_CLIENTE = @"
            SELECT TOP 1
                ISNULL(cpf,          '') AS cpf,
                ISNULL(cnpj,         '') AS cnpj,
                ISNULL(razaoSocial,  '') AS razaoSocial,
                ISNULL(nomeCompleto, '') AS nomeCompleto
            FROM TOTAL_CLIENTE_INFO";

        private const string SQL_TAMANHO = @"
            SELECT
                @@SERVERNAME                                          AS Servidor,
                CAST(SERVERPROPERTY('Edition')        AS VARCHAR(100)) AS Edicao,
                CAST(SERVERPROPERTY('ProductVersion') AS VARCHAR(50))  AS Versao,
                d.name                                                AS Banco,
                d.recovery_model_desc                                 AS RecoveryModel,
                CAST(SUM(CASE WHEN mf.type = 0 THEN mf.size END) * 8.0 / 1024 / 1024 AS DECIMAL(10,3)) AS TamanhoDados_GB,
                CAST(SUM(CASE WHEN mf.type = 1 THEN mf.size END) * 8.0 / 1024 / 1024 AS DECIMAL(10,3)) AS TamanhoLog_GB,
                CAST(
                    (SUM(CASE WHEN mf.type = 0 THEN mf.size END) * 8.0 / 1024 / 1024)
                    / 10.0 * 100
                AS DECIMAL(5,2)) AS PercentualExpress,
                CASE
                    WHEN CAST(SERVERPROPERTY('Edition') AS VARCHAR(100)) LIKE '%Express%'
                         AND (SUM(CASE WHEN mf.type = 0 THEN mf.size END) * 8.0 / 1024 / 1024) >= 10
                    THEN '🚨 LIMITE ATINGIDO (10GB)'
                    WHEN CAST(SERVERPROPERTY('Edition') AS VARCHAR(100)) LIKE '%Express%'
                         AND (SUM(CASE WHEN mf.type = 0 THEN mf.size END) * 8.0 / 1024 / 1024) >= 8
                    THEN '⚠ PROXIMO DO LIMITE (80%)'
                    WHEN CAST(SERVERPROPERTY('Edition') AS VARCHAR(100)) LIKE '%Express%'
                    THEN 'OK (Dentro do limite Express)'
                    ELSE 'Sem limite (Standard/Enterprise)'
                END AS StatusLimite
            FROM sys.databases d
            JOIN sys.master_files mf ON d.database_id = mf.database_id
            WHERE d.name = @dbName
            GROUP BY d.name, d.recovery_model_desc";

        public TelegramClient(BackupConfig cfg, string cicloAtual)
        {
            _cfg             = cfg;
            _ciclo           = cicloAtual;
            _proximaExecucao = DateTime.Now.AddHours(cfg.IntervalHoras);
        }

        // ── RAM do servidor (OS + SQL Server) ────────────────────────
        private (long DisponivelMB, long TotalMB, long SqlUsadaMB) ObterRamInfo()
        {
            try
            {
                using var conn = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new SqlCommand(@"
                    SELECT
                        sm.total_physical_memory_kb     / 1024,
                        sm.available_physical_memory_kb / 1024,
                        pm.physical_memory_in_use_kb    / 1024
                    FROM sys.dm_os_sys_memory sm
                    CROSS JOIN sys.dm_os_process_memory pm",
                    conn) { CommandTimeout = 10 };
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return (0L, 0L, 0L);
                var totalMB = r.IsDBNull(0) ? 0L : Convert.ToInt64(r.GetValue(0));
                var dispMB  = r.IsDBNull(1) ? 0L : Convert.ToInt64(r.GetValue(1));
                var sqlMB   = r.IsDBNull(2) ? 0L : Convert.ToInt64(r.GetValue(2));
                return (dispMB, totalMB, sqlMB);
            }
            catch { return (0L, 0L, 0L); }
        }

        // ── Espaço em disco — drive da PastaBase ──────────────────────
        private (decimal livreGB, decimal totalGB) ObterEspacoDisco()
        {
            try
            {
                if (!Directory.Exists(_cfg.PastaBase)) return (0m, 0m);
                var drive = new DriveInfo(Path.GetPathRoot(_cfg.PastaBase)!);
                var livre = drive.AvailableFreeSpace / 1_073_741_824m;
                var total = drive.TotalSize              / 1_073_741_824m;
                return (Math.Round(livre, 3), Math.Round(total, 3));
            }
            catch { return (0m, 0m); }
        }

        // ── Espaço em disco — todos os drives fixos ───────────────────
        // Retorna JSON compacto: [{"l":"C:","livre":50.1,"total":200.0}, ...]
        // A letra de cada drive inclui o ':' para ficar clara na UI.
        private string ObterDrivesJson()
        {
            try
            {
                var drives = DriveInfo.GetDrives()
                    .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                    .OrderBy(d => d.Name)
                    .Select(d => new
                    {
                        l     = d.Name.TrimEnd('\\'),   // "C:", "H:", etc.
                        livre = Math.Round(d.AvailableFreeSpace / 1_073_741_824m, 1),
                        total = Math.Round(d.TotalSize          / 1_073_741_824m, 1)
                    });
                var itens = drives.Select(d =>
                    $"{{\"l\":\"{d.l}\",\"livre\":{d.livre.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"total\":{d.total.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}");
                return "[" + string.Join(",", itens) + "]";
            }
            catch { return "[]"; }
        }

        public void EnviarOk(string msg, string? tipoOperacao = null)              => Enviar("OK",     msg, tipoOperacao);
        public void EnviarErro(string msg, string? tipoOperacao = null)          => Enviar("Erro",   msg, tipoOperacao);
        public void EnviarAlerta(string msg, string? tipoOperacao = null)        => Enviar("Alerta", msg, tipoOperacao);

        private void Enviar(string estado, string mensagem, string? tipoOperacaoOverride = null)
        {
            var ativoTelegram = _cfg.TelegramAtivo &&
                                !string.IsNullOrWhiteSpace(_cfg.TelegramToken) &&
                                !string.IsNullOrWhiteSpace(_cfg.TelegramChatId);

            var ativoMonitor  = _cfg.MonitorAtivo &&
                                !string.IsNullOrWhiteSpace(_cfg.MonitorUrl);

            if (!ativoTelegram && !ativoMonitor) return;

            // Aguarda ate 20s para garantir envio antes do processo encerrar
            Task.Run(async () =>
            {
                try
                {
                    var cliente    = ObterDadosCliente();
                    var tamanho    = ObterTamanhoDb();
                    var (livreGB, totalGB) = ObterEspacoDisco();
                    var drivesJson = ObterDrivesJson();
                    var (ramDispMB, ramTotalMB, sqlRamMB) = ObterRamInfo();

                    // ── 1. Telegram ────────────────────────────────────
                    if (ativoTelegram)
                    {
                        try
                        {
                            var texto = MontarMensagemTelegram(estado, mensagem, cliente, tamanho, livreGB, totalGB, ramDispMB, ramTotalMB, sqlRamMB);
                            await EnviarTelegramAsync(texto);
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn($"[Telegram] Falha: {ex.Message}");
                        }
                    }

                    // ── 2. API Monitor (Render) ────────────────────────
                    if (ativoMonitor)
                    {
                        try
                        {
                            await EnviarMonitorAsync(estado, mensagem, cliente, tamanho, livreGB, totalGB, drivesJson, tipoOperacaoOverride, ramDispMB, ramTotalMB, sqlRamMB);
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn($"[Monitor] Falha: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Notificacao] Erro geral: {ex.Message}");
                }
            }).Wait(TimeSpan.FromSeconds(20));
        }

        // ── Telegram: texto formatado ─────────────────────────────────
        private string MontarMensagemTelegram(
            string estado, string mensagem,
            ClienteInfo? cliente, TamanhoDbInfo? tamanho,
            decimal livreGB, decimal totalGB,
            long ramDispMB = 0L, long ramTotalMB = 0L, long sqlRamMB = 0L)
        {
            var emoji = estado switch
            {
                "OK"     => "✅",
                "Erro"   => "🚨",
                "Alerta" => "⚠️",
                _        => "ℹ️"
            };

            var sb = new StringBuilder();
            sb.AppendLine($"{emoji} SqlBackup — {estado}");
            sb.AppendLine($"📅 {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
            sb.AppendLine();

            if (cliente != null)
            {
                var doc  = !string.IsNullOrWhiteSpace(cliente.Cnpj)        ? $"CNPJ: {cliente.Cnpj}"
                         : !string.IsNullOrWhiteSpace(cliente.Cpf)         ? $"CPF:  {cliente.Cpf}"
                         : "";
                var nome = !string.IsNullOrWhiteSpace(cliente.RazaoSocial)  ? cliente.RazaoSocial
                         : !string.IsNullOrWhiteSpace(cliente.NomeCompleto) ? cliente.NomeCompleto
                         : "—";
                sb.AppendLine("👤 Cliente");
                if (!string.IsNullOrEmpty(doc)) sb.AppendLine($"  {doc}");
                sb.AppendLine($"  {nome}");
                sb.AppendLine();
            }

            sb.AppendLine("💾 Backup");
            sb.AppendLine($"  Banco : {_cfg.DbName}");
            sb.AppendLine($"  Ciclo : {_ciclo}");

            // Detecta tipo de operação pelo nome do arquivo na mensagem
            var tipoOp = mensagem.Contains("_log_")  ? "📋 Log de transação"
                       : mensagem.Contains("_dif_")  ? "📌 Diferencial (âncora)"
                       : mensagem.Contains("_inc_")  ? "📦 Diferencial"
                       : mensagem.Contains("_full_") ? "🗄 FULL"
                       : "📦 Diferencial";
            sb.AppendLine($"  Tipo  : {tipoOp}");
            sb.AppendLine($"  Status: {mensagem}");
            sb.AppendLine();

            if (tamanho != null)
            {
                sb.AppendLine("📊 Banco de Dados");
                sb.AppendLine($"  Servidor : {tamanho.Servidor}");
                sb.AppendLine($"  Edicao   : {tamanho.Edicao}");
                sb.AppendLine($"  Versao   : {tamanho.Versao}");
                sb.AppendLine($"  Recovery : {tamanho.RecoveryModel}");
                sb.AppendLine($"  Dados    : {tamanho.TamanhoDados:F3} GB");
                sb.AppendLine($"  Log      : {tamanho.TamanhoLog:F3} GB");
                if (tamanho.Edicao.Contains("Express", StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine($"  Express  : {tamanho.PercentualExpress:F1}% de 10 GB");
                sb.AppendLine($"  {tamanho.StatusLimite}");
            }

            // ── Disco de backup ────────────────────────────────────────
            if (totalGB > 0)
            {
                sb.AppendLine();
                sb.AppendLine("💽 Disco de Backup");
                sb.AppendLine($"  Livre    : {livreGB:F1} GB de {totalGB:F1} GB");
                if (totalGB > 0)
                {
                    var usadoPct = (totalGB - livreGB) / totalGB * 100m;
                    var aviso    = livreGB < 5   ? " 🚨 CRÍTICO" :
                                   livreGB < 20  ? " ⚠️ Alerta"  : "";
                    sb.AppendLine($"  Uso      : {usadoPct:F1}%{aviso}");
                }
            }

            // ── RAM do servidor ────────────────────────────────────────
            if (ramTotalMB > 0)
            {
                sb.AppendLine();
                sb.AppendLine("🧠 RAM do Servidor");
                var ramTotGB  = ramTotalMB / 1024m;
                var ramDispGB = ramDispMB   / 1024m;
                var ramUsoPct = ramTotalMB > 0 ? (ramTotalMB - ramDispMB) * 100m / ramTotalMB : 0m;
                var ramAviso  = ramUsoPct >= 85 ? " 🚨 CRÍTICO" :
                                ramUsoPct >= 70 ? " ⚠️ Pressão"  : "";
                sb.AppendLine($"  Total     : {ramTotGB:F1} GB");
                sb.AppendLine($"  Disponível: {ramDispGB:F1} GB");
                sb.AppendLine($"  Uso SO    : {ramUsoPct:F1}%{ramAviso}");
                if (sqlRamMB > 0)
                {
                    var sqlGB    = sqlRamMB / 1024m;
                    var sqlPct   = ramTotalMB > 0 ? sqlRamMB * 100m / ramTotalMB : 0m;
                    sb.AppendLine($"  SQL Server: {sqlGB:F1} GB ({sqlPct:F1}% da RAM)");
                }
            }

            // ── Agendamento configurado ────────────────────────────────
            sb.AppendLine();
            sb.AppendLine("🗓 Agendamento");
            var diasFull = _cfg.DiasFull != null && _cfg.DiasFull.Count > 0
                ? string.Join(", ", _cfg.DiasFull)
                : "—";
            sb.AppendLine($"  FULL        : {diasFull} às {_cfg.HoraFull}");
            sb.AppendLine($"  Incremental : a cada {_cfg.IntervalHoras}h");
            if (!string.IsNullOrWhiteSpace(_cfg.DiaSemanaDbcc))
                sb.AppendLine($"  DBCC        : {_cfg.DiaSemanaDbcc} às {_cfg.HoraDbcc}");
            if (!string.IsNullOrWhiteSpace(_cfg.DiaSemanaIndices))
                sb.AppendLine($"  Índices     : {_cfg.DiaSemanaIndices} às {_cfg.HoraIndices}");

            return sb.ToString().TrimEnd();
        }

        // ── Telegram: HTTP ────────────────────────────────────────────
        private async Task EnviarTelegramAsync(string texto)
        {
            var url = $"https://api.telegram.org/bot{_cfg.TelegramToken}/sendMessage";

            var textoEsc = texto
                .Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");

            var json = $"{{\"chat_id\":\"{_cfg.TelegramChatId}\",\"text\":\"{textoEsc}\"}}";
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var resp = await _http.PostAsync(url, content);

            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync();
                Logger.Warn($"[Telegram] HTTP {(int)resp.StatusCode}: {body}");
            }
            else Logger.Info("[Telegram] Notificacao enviada.");
        }

        // ── Monitor API (Render): JSON estruturado ────────────────────
        private async Task EnviarMonitorAsync(
            string estado, string mensagem,
            ClienteInfo? cliente, TamanhoDbInfo? tamanho,
            decimal livreGB, decimal totalGB, string drivesJson = "[]",
            string? tipoOperacaoOverride = null,
            long ramDispMB = 0L, long ramTotalMB = 0L, long sqlRamMB = 0L)
        {
            var url = _cfg.MonitorUrl.TrimEnd('/') + "/api/backup";

            // Resolve nome e documento — mesma lógica do Telegram
            var clienteNome = cliente != null
                ? (!string.IsNullOrWhiteSpace(cliente.RazaoSocial)  ? cliente.RazaoSocial
                 : !string.IsNullOrWhiteSpace(cliente.NomeCompleto) ? cliente.NomeCompleto : "")
                : "";

            var clienteCNPJ = cliente != null
                ? (!string.IsNullOrWhiteSpace(cliente.Cnpj) ? cliente.Cnpj
                 : !string.IsNullOrWhiteSpace(cliente.Cpf)  ? cliente.Cpf : "")
                : "";

            // Extrai nome do arquivo da mensagem (ex: "food_inc_020326_0115.bak")
            var nomeArquivo = "";
            var match = System.Text.RegularExpressions.Regex.Match(mensagem, @"\w+\.bak");
            if (match.Success) nomeArquivo = match.Value;

            // Detecta tipo de operação pelo nome do arquivo na mensagem.
            // tipoOperacaoOverride tem prioridade — usado por alertas consultativos
            // (SugestaoReversaoSimple, etc.) que não têm arquivo .bak na mensagem.
            var tipoOperacao = tipoOperacaoOverride
                             ?? (nomeArquivo.Contains("_log_")  ? "Log"
                               : nomeArquivo.Contains("_dif_")  ? "Diferencial (âncora)"
                               : nomeArquivo.Contains("_inc_")  ? "Diferencial"
                               : nomeArquivo.Contains("_full_") ? "Full"
                               : "Diferencial");

            // Estratégia: usa o Recovery Model REAL do sys.databases quando disponível.
            // Nunca deriva apenas pelo arquivo — FULL backups ocorrem nos dois modos,
            // e mensagens de alerta consultivo (SugestaoReversaoSimple, PressaoMemoria
            // etc.) não têm arquivo .bak, caindo no default "Diferencial" erroneamente.
            var estrategia = (tamanho?.RecoveryModel == "FULL" || tamanho?.RecoveryModel == "BULK_LOGGED")
                ? "Full"
                : tipoOperacao is "Log" or "Diferencial (âncora)"
                    ? "Full"     // esses tipos de arquivo só existem no modo FULL+LOG
                    : "Simple";

            // Monta JSON com os campos exatos do BackupLog
            var sb = new StringBuilder();
            sb.Append('{');
            sb.Append($"\"DataExecucao\":\"{DateTime.Now:O}\",");
            sb.Append($"\"ClienteNome\":{Jstr(clienteNome)},");
            sb.Append($"\"ClienteCNPJ\":{Jstr(clienteCNPJ)},");
            sb.Append($"\"BancoNome\":{Jstr(_cfg.DbName)},");
            sb.Append($"\"TipoBackup\":{Jstr(estado)},");         // OK | Erro | Alerta
            sb.Append($"\"Status\":{Jstr(mensagem)},");            // mensagem descritiva
            sb.Append($"\"NomeArquivo\":{Jstr(nomeArquivo)},");
            sb.Append($"\"Estrategia\":{Jstr(estrategia)},");
            sb.Append($"\"TipoOperacao\":{Jstr(tipoOperacao)},");
            sb.Append($"\"Ciclo\":{Jstr(_ciclo)},");
            sb.Append($"\"Servidor\":{Jstr(tamanho?.Servidor)},");
            sb.Append($"\"Edicao\":{Jstr(tamanho?.Edicao)},");
            sb.Append($"\"Versao\":{Jstr(tamanho?.Versao)},");
            sb.Append($"\"Recovery\":{Jstr(tamanho?.RecoveryModel)},");
            sb.Append($"\"TamanhoDadosGB\":{Jnum(tamanho?.TamanhoDados)},");
            sb.Append($"\"TamanhoLogGB\":{Jnum(tamanho?.TamanhoLog)},");
            sb.Append($"\"PercentualExpress\":{Jnum(tamanho?.PercentualExpress)},");
            sb.Append($"\"StatusLimite\":{Jstr(tamanho?.StatusLimite)},");
            sb.Append($"\"IntervalHoras\":{_cfg.IntervalHoras},");
            sb.Append($"\"ProximaExecucao\":\"{_proximaExecucao:O}\",");
            // ── Agendamento ────────────────────────────────────────────
            var diasFullStr = _cfg.DiasFull  != null ? string.Join(",", _cfg.DiasFull)  : "";
            var diasIncStr  = _cfg.DiasIncremental != null ? string.Join(",", _cfg.DiasIncremental) : "";
            sb.Append($"\"DiasFull\":{Jstr(diasFullStr)},");
            sb.Append($"\"HoraFull\":{Jstr(_cfg.HoraFull)},");
            sb.Append($"\"DiasIncremental\":{Jstr(diasIncStr)},");
            sb.Append($"\"JanelaFullInicio\":{Jstr(_cfg.JanelaFullInicio)},");
            sb.Append($"\"JanelaFullFim\":{Jstr(_cfg.JanelaFullFim)},");
            sb.Append($"\"DiaSemanaDbcc\":{Jstr(_cfg.DiaSemanaDbcc)},");
            sb.Append($"\"HoraDbcc\":{Jstr(_cfg.HoraDbcc)},");
            sb.Append($"\"DiaSemanaIndices\":{Jstr(_cfg.DiaSemanaIndices)},");
            sb.Append($"\"HoraIndices\":{Jstr(_cfg.HoraIndices)},");
            // ── Disco ──────────────────────────────────────────────────
            sb.Append($"\"EspacoLivreGB\":{Jnum(livreGB)},");
            sb.Append($"\"EspacoTotalGB\":{Jnum(totalGB)},");
            sb.Append($"\"DrivesJson\":{Jstr(drivesJson)},");
            sb.Append($"\"RamDisponivelMB\":{ramDispMB},");
            sb.Append($"\"RamTotalMB\":{ramTotalMB},");
            sb.Append($"\"SqlRamUsadaMB\":{sqlRamMB},");
            var versaoMotor = System.Reflection.Assembly.GetExecutingAssembly()
                                  .GetName().Version?.ToString(4) ?? "0.0.0.0";
            sb.Append($"\"VersaoMotor\":{Jstr(versaoMotor)}");
            sb.Append('}');

            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("X-Api-Key", _cfg.MonitorApiKey);
            req.Content = new StringContent(sb.ToString(), Encoding.UTF8, "application/json");

            var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync();
                Logger.Warn($"[Monitor] HTTP {(int)resp.StatusCode}: {body}");
            }
            else Logger.Info("[Monitor] Evento registrado na API.");
        }

        // ── JSON helpers ──────────────────────────────────────────────
        private static string Jstr(string? v) =>
            v == null ? "null" :
            $"\"{v.Replace("\\","\\\\").Replace("\"","\\\"").Replace("\n","\\n").Replace("\r","")}\"";

        private static string Jnum(decimal? v) =>
            v == null ? "null" : v.Value.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);

        // ── SQL helpers ───────────────────────────────────────────────
        private ClienteInfo? ObterDadosCliente()
        {
            try
            {
                using var conn   = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd    = new SqlCommand(SQL_CLIENTE, conn) { CommandTimeout = 15 };
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                return new ClienteInfo(
                    reader.GetString(0), reader.GetString(1),
                    reader.GetString(2), reader.GetString(3));
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Telegram] Dados do cliente indisponiveis: {ex.Message}");
                return null;
            }
        }

        private TamanhoDbInfo? ObterTamanhoDb()
        {
            try
            {
                using var conn = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new SqlCommand(SQL_TAMANHO, conn) { CommandTimeout = 30 };
                cmd.Parameters.AddWithValue("@dbName", _cfg.DbName);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return null;
                return new TamanhoDbInfo(
                    r.GetString(r.GetOrdinal("Servidor")),
                    r.GetString(r.GetOrdinal("Edicao")),
                    r.GetString(r.GetOrdinal("Versao")),
                    r.GetString(r.GetOrdinal("Banco")),
                    r.GetString(r.GetOrdinal("RecoveryModel")),
                    r.IsDBNull(r.GetOrdinal("TamanhoDados_GB"))   ? 0m : r.GetDecimal(r.GetOrdinal("TamanhoDados_GB")),
                    r.IsDBNull(r.GetOrdinal("TamanhoLog_GB"))     ? 0m : r.GetDecimal(r.GetOrdinal("TamanhoLog_GB")),
                    r.IsDBNull(r.GetOrdinal("PercentualExpress")) ? 0m : r.GetDecimal(r.GetOrdinal("PercentualExpress")),
                    r.GetString(r.GetOrdinal("StatusLimite")));
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Telegram] Tamanho do banco indisponivel: {ex.Message}");
                return null;
            }
        }

        private record ClienteInfo(string Cpf, string Cnpj, string RazaoSocial, string NomeCompleto);
        private record TamanhoDbInfo(
            string  Servidor, string  Edicao,    string  Versao,
            string  Banco,    string  RecoveryModel,
            decimal TamanhoDados, decimal TamanhoLog,
            decimal PercentualExpress, string StatusLimite);
    }
}