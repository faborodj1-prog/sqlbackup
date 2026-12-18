using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace SqlBackup
{
    /// <summary>
    /// Busca overrides de configuração do Monitor remoto (Render) e os aplica
    /// na BackupConfig em memória antes de iniciar o backup.
    ///
    /// CAMPOS SINCRONIZADOS (sem credenciais — apenas agendamento e thresholds):
    ///   DiasFull, HoraFull, DiasIncremental, IntervalHoras
    ///   JanelaFullInicio, JanelaFullFim
    ///   DiaSemanaDbcc, HoraDbcc, DiaSemanaIndices, HoraIndices
    ///   ThresholdSimpleGB, ThresholdModificadoPercent, ThresholdLogPercent
    ///   ReservaMemoriaPercent, AlertaEspacoLivreGB, AlertaLogsCicloGB, EspacoMinimoGB
    ///   MaxDiasZip, MaxDiasAnteriores
    ///
    /// CAMPOS NÃO SINCRONIZADOS (ficam apenas no appsettings.json local):
    ///   ConnectionString, Usuario, Senha, TelegramToken, TelegramChatId
    ///   MonitorUrl, MonitorApiKey, Instance, Porta
    ///
    /// COMPORTAMENTO:
    ///   - Falha silenciosa: se o monitor estiver offline, usa config local
    ///   - Sem cache local: a cada execução busca a config mais recente
    ///   - Se o banco não tiver config remota (404), usa config local integralmente
    ///   - URL: /api/config/{cnpjNorm}/{banco}  (cnpjNorm = CNPJ só com dígitos)
    /// </summary>
    public class ConfigSync
    {
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
        private readonly BackupConfig _cfg;

        private const string SQL_CNPJ = @"
            SELECT TOP 1 ISNULL(cnpj, '') AS cnpj
            FROM TOTAL_CLIENTE_INFO";

        public ConfigSync(BackupConfig cfg) => _cfg = cfg;

        public void SincronizarSeAtualizado()
        {
            if (!_cfg.MonitorAtivo ||
                string.IsNullOrWhiteSpace(_cfg.MonitorUrl) ||
                string.IsNullOrWhiteSpace(_cfg.MonitorApiKey))
                return;

            try
            {
                // CNPJ normalizado (só dígitos) — lido da tabela TOTAL_CLIENTE_INFO
                var cnpjNorm = ObterCnpjNorm();

                // Endpoint: /api/config/{cnpjNorm}/{banco}
                var url = $"{_cfg.MonitorUrl.TrimEnd('/')}/api/config" +
                          $"/{Uri.EscapeDataString(cnpjNorm)}" +
                          $"/{Uri.EscapeDataString(_cfg.DbName)}";

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("X-Api-Key", _cfg.MonitorApiKey);

                var resp = _http.SendAsync(req).GetAwaiter().GetResult();

                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    Logger.Info("[ConfigSync] Sem config remota para este banco — usando appsettings.json local.");
                    return;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    Logger.Warn($"[ConfigSync] Monitor retornou HTTP {(int)resp.StatusCode} — usando config local.");
                    return;
                }

                var json   = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                var remote = JsonSerializer.Deserialize<RemoteConfigDto>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (remote == null) return;

                AplicarRemoto(remote);
                Logger.Info($"[ConfigSync] Config remota aplicada — banco: {_cfg.DbName} | " +
                            $"CNPJ: {cnpjNorm} | atualizada em {remote.UpdatedAt:dd/MM/yyyy HH:mm} UTC");

                // Persiste as alterações no appsettings.json local.
                // Garante que a config remota sobreviva a restarts do motor,
                // fique visível no SqlBackupConfig.exe e seja usada mesmo se
                // o monitor estiver offline na próxima execução.
                // Campos sensíveis (Senha, Token, etc.) nunca são tocados.
                PersistirNoJson();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ConfigSync] Falha ao buscar config remota (não crítico): {ex.Message}");
                Logger.Warn("[ConfigSync] Usando configuração local do appsettings.json.");
            }
        }

        // ── Obtém CNPJ normalizado (só dígitos) da tabela TOTAL_CLIENTE_INFO ──
        // Retorna string vazia em caso de falha — config ainda é buscada com CNPJ vazio.
        private string ObterCnpjNorm()
        {
            try
            {
                using var conn = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd  = new SqlCommand(SQL_CNPJ, conn) { CommandTimeout = 10 };
                var result = cmd.ExecuteScalar();
                var cnpj   = result?.ToString() ?? "";
                // Normaliza: mantém apenas dígitos
                return new string(cnpj.Where(char.IsDigit).ToArray());
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ConfigSync] Não foi possível obter CNPJ (usando vazio): {ex.Message}");
                return "";
            }
        }

        // ── Persiste campos sincronizados no appsettings.json local ──
        // Usa JsonNode para atualização parcial: preserva credenciais e
        // quaisquer outras chaves que não fazem parte da sincronização remota.
        // Falha silenciosa — nunca interrompe o backup se o arquivo estiver
        // bloqueado ou o diretório for somente-leitura.
        private void PersistirNoJson()
        {
            try
            {
                var caminhoJson = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                if (!File.Exists(caminhoJson)) return;

                var json = File.ReadAllText(caminhoJson, Encoding.UTF8);
                var node = JsonNode.Parse(json);
                if (node == null) return;

                // Navega até o nó "Backup"
                if (node["Backup"] is not JsonObject backup)
                    return;

                // ── Campos de agendamento ──────────────────────────────
                if (_cfg.DiasFull?.Count > 0)
                    backup["DiasFull"] = JsonSerializer.SerializeToNode(_cfg.DiasFull);

                if (!string.IsNullOrWhiteSpace(_cfg.HoraFull))
                    backup["HoraFull"] = _cfg.HoraFull;

                if (_cfg.DiasIncremental != null)
                    backup["DiasIncremental"] = JsonSerializer.SerializeToNode(_cfg.DiasIncremental);

                if (_cfg.IntervalHoras > 0)
                    backup["IntervalHoras"] = _cfg.IntervalHoras;

                if (!string.IsNullOrWhiteSpace(_cfg.JanelaFullInicio))
                    backup["JanelaFullInicio"] = _cfg.JanelaFullInicio;

                if (!string.IsNullOrWhiteSpace(_cfg.JanelaFullFim))
                    backup["JanelaFullFim"] = _cfg.JanelaFullFim;

                // ── Manutenção — modo ─────────────────────────────────
                backup["ManutencaoInteligente"]    = _cfg.ManutencaoInteligente;
                backup["LimiteConexoesManutencao"] = _cfg.LimiteConexoesManutencao;
                backup["LimiteCpuManutencao"]      = _cfg.LimiteCpuManutencao;
                backup["MaxHorasAguardarManutencao"] = _cfg.MaxHorasAguardarManutencao;

                // ── Manutenção — DBCC (string vazia = desativado) ─────
                backup["DiaSemanaDbcc"] = _cfg.DiaSemanaDbcc ?? "";
                backup["HoraDbcc"]      = _cfg.HoraDbcc      ?? "";

                // ── Manutenção — Índices ───────────────────────────────
                backup["DiaSemanaIndices"]     = _cfg.DiaSemanaIndices ?? "";
                backup["HoraIndices"]          = _cfg.HoraIndices      ?? "";
                backup["ThresholdFragmentacao"] = _cfg.ThresholdFragmentacao;
                backup["ThresholdRebuild"]      = _cfg.ThresholdRebuild;

                // ── Thresholds ────────────────────────────────────────
                if (_cfg.ThresholdSimpleGB >= 0)
                    backup["ThresholdSimpleGB"] = _cfg.ThresholdSimpleGB;

                if (_cfg.ThresholdModificadoPercent >= 0)
                    backup["ThresholdModificadoPercent"] = _cfg.ThresholdModificadoPercent;

                if (_cfg.ThresholdLogPercent >= 0)
                    backup["ThresholdLogPercent"] = _cfg.ThresholdLogPercent;

                if (_cfg.ReservaMemoriaPercent >= 0)
                    backup["ReservaMemoriaPercent"] = _cfg.ReservaMemoriaPercent;

                if (_cfg.AlertaEspacoLivreGB >= 0)
                    backup["AlertaEspacoLivreGB"] = _cfg.AlertaEspacoLivreGB;

                if (_cfg.AlertaLogsCicloGB >= 0)
                    backup["AlertaLogsCicloGB"] = _cfg.AlertaLogsCicloGB;

                if (_cfg.EspacoMinimoGB >= 0)
                    backup["EspacoMinimoGB"] = _cfg.EspacoMinimoGB;

                // ── Retenção ──────────────────────────────────────────
                if (_cfg.MaxDiasZip > 0)
                    backup["MaxDiasZip"] = _cfg.MaxDiasZip;

                if (_cfg.MaxQuebrasZip > 0)
                    backup["MaxQuebrasZip"] = _cfg.MaxQuebrasZip;

                if (_cfg.MaxDiasAnteriores > 0)
                    backup["MaxDiasAnteriores"] = _cfg.MaxDiasAnteriores;

                // ── Chaves de funcionalidade ──────────────────────────
                backup["BackupAtivo"] = _cfg.BackupAtivo;
                backup["CompactarCicloAtivo"] = _cfg.CompactarCicloAtivo;
                backup["LimpezaZipAtiva"] = _cfg.LimpezaZipAtiva;
                backup["VerificarBackupAtivo"] = _cfg.VerificarBackupAtivo;
                backup["VerificarEspacoAtivo"] = _cfg.VerificarEspacoAtivo;
                backup["ManutencaoAtiva"] = _cfg.ManutencaoAtiva;
                backup["ShrinkLogAtivo"] = _cfg.ShrinkLogAtivo;
                backup["MemoriaAtiva"] = _cfg.MemoriaAtiva;
                backup["AlertasAtivo"] = _cfg.AlertasAtivo;
                backup["XmlSyncAtivo"] = _cfg.XmlSyncAtivo;
                backup["AppConfigSyncAtivo"] = _cfg.AppConfigSyncAtivo;
                backup["AutoUpdateAtivo"] = _cfg.AutoUpdateAtivo;

                var novoJson = node.ToJsonString(
                    new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(caminhoJson, novoJson, Encoding.UTF8);

                Logger.Info("[ConfigSync] appsettings.json atualizado com config remota.");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ConfigSync] Não foi possível persistir em appsettings.json: {ex.Message}");
            }
        }

        // ── Aplica apenas campos não-sensíveis ────────────────────────
        private void AplicarRemoto(RemoteConfigDto r)
        {
            if (r.DiasFull?.Count > 0)
                _cfg.DiasFull = r.DiasFull.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (!string.IsNullOrWhiteSpace(r.HoraFull))
                _cfg.HoraFull = r.HoraFull;

            if (r.DiasIncremental != null)
                _cfg.DiasIncremental = r.DiasIncremental.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (r.IntervalHoras > 0)
                _cfg.IntervalHoras = r.IntervalHoras;

            if (!string.IsNullOrWhiteSpace(r.JanelaFullInicio))
                _cfg.JanelaFullInicio = r.JanelaFullInicio;

            if (!string.IsNullOrWhiteSpace(r.JanelaFullFim))
                _cfg.JanelaFullFim = r.JanelaFullFim;

            // Modo inteligente
            if (r.ManutencaoInteligente.HasValue)
                _cfg.ManutencaoInteligente = r.ManutencaoInteligente.Value;

            if (r.LimiteConexoesManutencao >= 0)
                _cfg.LimiteConexoesManutencao = r.LimiteConexoesManutencao;

            if (r.LimiteCpuManutencao >= 0)
                _cfg.LimiteCpuManutencao = r.LimiteCpuManutencao;

            if (r.MaxHorasAguardarManutencao >= 0)
                _cfg.MaxHorasAguardarManutencao = r.MaxHorasAguardarManutencao;

            // DBCC — usa DbccAtivo para controlar ativar/desativar explicitamente
            if (r.DbccAtivo.HasValue && !r.DbccAtivo.Value)
            {
                _cfg.DiaSemanaDbcc = "";
                _cfg.HoraDbcc      = "";
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(r.DiaSemanaDbcc)) _cfg.DiaSemanaDbcc = r.DiaSemanaDbcc;
                if (!string.IsNullOrWhiteSpace(r.HoraDbcc))      _cfg.HoraDbcc      = r.HoraDbcc;
            }

            // Índices — idem
            if (r.IndicesAtivo.HasValue && !r.IndicesAtivo.Value)
            {
                _cfg.DiaSemanaIndices = "";
                _cfg.HoraIndices      = "";
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(r.DiaSemanaIndices)) _cfg.DiaSemanaIndices = r.DiaSemanaIndices;
                if (!string.IsNullOrWhiteSpace(r.HoraIndices))      _cfg.HoraIndices      = r.HoraIndices;
            }

            if (r.ThresholdFragmentacao >= 0)
                _cfg.ThresholdFragmentacao = r.ThresholdFragmentacao;

            if (r.ThresholdRebuild >= 0)
                _cfg.ThresholdRebuild = r.ThresholdRebuild;

            if (r.ThresholdSimpleGB >= 0)
                _cfg.ThresholdSimpleGB = r.ThresholdSimpleGB;

            if (r.ThresholdModificadoPercent >= 0)
                _cfg.ThresholdModificadoPercent = r.ThresholdModificadoPercent;

            if (r.ThresholdLogPercent >= 0)
                _cfg.ThresholdLogPercent = r.ThresholdLogPercent;

            if (r.ReservaMemoriaPercent >= 0)
                _cfg.ReservaMemoriaPercent = r.ReservaMemoriaPercent;

            if (r.AlertaEspacoLivreGB >= 0)
                _cfg.AlertaEspacoLivreGB = r.AlertaEspacoLivreGB;

            if (r.AlertaLogsCicloGB >= 0)
                _cfg.AlertaLogsCicloGB = r.AlertaLogsCicloGB;

            if (r.EspacoMinimoGB >= 0)
                _cfg.EspacoMinimoGB = r.EspacoMinimoGB;

            if (r.MaxDiasZip > 0)
                _cfg.MaxDiasZip = r.MaxDiasZip;

            if (r.MaxQuebrasZip > 0)
                _cfg.MaxQuebrasZip = r.MaxQuebrasZip;

            if (r.MaxDiasAnteriores > 0)
                _cfg.MaxDiasAnteriores = r.MaxDiasAnteriores;

            // ── Chaves de funcionalidade (Sim/Não) ───────────────
            if (r.BackupAtivo.HasValue) _cfg.BackupAtivo = r.BackupAtivo.Value;
            if (r.CompactarCicloAtivo.HasValue) _cfg.CompactarCicloAtivo = r.CompactarCicloAtivo.Value;
            if (r.LimpezaZipAtiva.HasValue) _cfg.LimpezaZipAtiva = r.LimpezaZipAtiva.Value;
            if (r.VerificarBackupAtivo.HasValue) _cfg.VerificarBackupAtivo = r.VerificarBackupAtivo.Value;
            if (r.VerificarEspacoAtivo.HasValue) _cfg.VerificarEspacoAtivo = r.VerificarEspacoAtivo.Value;
            if (r.ManutencaoAtiva.HasValue) _cfg.ManutencaoAtiva = r.ManutencaoAtiva.Value;
            if (r.ShrinkLogAtivo.HasValue) _cfg.ShrinkLogAtivo = r.ShrinkLogAtivo.Value;
            if (r.MemoriaAtiva.HasValue) _cfg.MemoriaAtiva = r.MemoriaAtiva.Value;
            if (r.AlertasAtivo.HasValue) _cfg.AlertasAtivo = r.AlertasAtivo.Value;
            if (r.XmlSyncAtivo.HasValue) _cfg.XmlSyncAtivo = r.XmlSyncAtivo.Value;
            if (r.AppConfigSyncAtivo.HasValue) _cfg.AppConfigSyncAtivo = r.AppConfigSyncAtivo.Value;
            if (r.AutoUpdateAtivo.HasValue) _cfg.AutoUpdateAtivo = r.AutoUpdateAtivo.Value;
        }
    }

    // ── DTO que espelha o JSON retornado pela API ─────────────────────
    // Valores -1 em int indicam "não definido" (não sobrescreve local)
    internal class RemoteConfigDto
    {
        public List<string>? DiasFull                   { get; set; }
        public string?       HoraFull                   { get; set; }
        public List<string>? DiasIncremental            { get; set; }
        public int           IntervalHoras              { get; set; }
        public string?       JanelaFullInicio           { get; set; }
        public string?       JanelaFullFim              { get; set; }
        // Manutenção — modo
        public bool?         ManutencaoInteligente      { get; set; }
        public int           LimiteConexoesManutencao   { get; set; } = -1;
        public int           LimiteCpuManutencao        { get; set; } = -1;
        public int           MaxHorasAguardarManutencao { get; set; } = -1;
        // Manutenção — DBCC
        public bool?         DbccAtivo                  { get; set; }
        public string?       DiaSemanaDbcc              { get; set; }
        public string?       HoraDbcc                   { get; set; }
        // Manutenção — Índices
        public bool?         IndicesAtivo               { get; set; }
        public string?       DiaSemanaIndices           { get; set; }
        public string?       HoraIndices                { get; set; }
        public int           ThresholdFragmentacao      { get; set; } = -1;
        public int           ThresholdRebuild           { get; set; } = -1;
        // Thresholds
        public int           ThresholdSimpleGB          { get; set; } = -1;
        public int           ThresholdModificadoPercent { get; set; } = -1;
        public int           ThresholdLogPercent        { get; set; } = -1;
        public int           ReservaMemoriaPercent      { get; set; } = -1;
        public int           AlertaEspacoLivreGB        { get; set; } = -1;
        public int           AlertaLogsCicloGB          { get; set; } = -1;
        public int           EspacoMinimoGB             { get; set; } = -1;
        public int           MaxDiasZip                 { get; set; }
        public int           MaxQuebrasZip              { get; set; }
        public int           MaxDiasAnteriores          { get; set; }
        // Chaves de funcionalidade (null = não definido; não sobrescreve o local)
        public bool?         BackupAtivo                { get; set; }
        public bool?         CompactarCicloAtivo        { get; set; }
        public bool?         LimpezaZipAtiva            { get; set; }
        public bool?         VerificarBackupAtivo       { get; set; }
        public bool?         VerificarEspacoAtivo       { get; set; }
        public bool?         ManutencaoAtiva            { get; set; }
        public bool?         ShrinkLogAtivo             { get; set; }
        public bool?         MemoriaAtiva               { get; set; }
        public bool?         AlertasAtivo               { get; set; }
        public bool?         XmlSyncAtivo               { get; set; }
        public bool?         AppConfigSyncAtivo         { get; set; }
        public bool?         AutoUpdateAtivo            { get; set; }
        public DateTime      UpdatedAt                  { get; set; }
    }
}
