using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace SqlBackup
{
    /// <summary>
    /// Sincroniza TOTAL_CONFIG do banco de dados da aplicação com o monitor remoto.
    ///
    /// FLUXO:
    ///   1. Lê enderecoBackup e qtdDiasApagarBkp de TOTAL_CONFIG no banco
    ///   2. GET /api/appconfig/{cnpjNorm}/{banco}
    ///      - 404: PUT com valores locais (semeadura inicial)
    ///      - 200: aplica valores remotos no TOTAL_CONFIG via UPDATE
    ///   3. Cria pasta enderecoBackup se não existir e caminho for absoluto
    ///
    /// FALHA SILENCIOSA: nunca interrompe o backup.
    /// Só roda se MonitorAtivo = true e MonitorUrl/ApiKey estiverem configurados.
    /// </summary>
    public class AppConfigSync
    {
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
        private readonly BackupConfig _cfg;

        private const string SQL_CNPJ = @"
            SELECT TOP 1 ISNULL(cnpj, '') AS cnpj
            FROM TOTAL_CLIENTE_INFO";

        private const string SQL_GET = @"
            SELECT TOP 1 enderecoBackup, qtdDiasApagarBkp FROM TOTAL_CONFIG";

        private const string SQL_UPDATE = @"
            UPDATE TOTAL_CONFIG SET enderecoBackup = @end, qtdDiasApagarBkp = @dias";

        public AppConfigSync(BackupConfig cfg) => _cfg = cfg;

        public void SincronizarSeAtualizado()
        {
            if (!_cfg.MonitorAtivo ||
                string.IsNullOrWhiteSpace(_cfg.MonitorUrl) ||
                string.IsNullOrWhiteSpace(_cfg.MonitorApiKey))
                return;

            try
            {
                var cnpjNorm = ObterCnpjNorm();

                var url = $"{_cfg.MonitorUrl.TrimEnd('/')}/api/appconfig" +
                          $"/{Uri.EscapeDataString(cnpjNorm)}" +
                          $"/{Uri.EscapeDataString(_cfg.DbName)}";

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("X-Api-Key", _cfg.MonitorApiKey);

                var resp = _http.SendAsync(req).GetAwaiter().GetResult();

                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // Sem config remota — semeia o monitor com os valores locais do TOTAL_CONFIG
                    var local = LerTotalConfig();
                    if (local.HasValue)
                    {
                        SemearMonitor(url, local.Value.enderecoBackup, local.Value.qtdDias);
                        Logger.Info($"[AppConfigSync] Valores de TOTAL_CONFIG semeados no monitor — banco: {_cfg.DbName}");
                    }
                    else
                    {
                        Logger.Info("[AppConfigSync] TOTAL_CONFIG não encontrado ou vazio — nenhuma ação.");
                    }
                    return;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    Logger.Warn($"[AppConfigSync] Monitor retornou HTTP {(int)resp.StatusCode} — sem alteração.");
                    return;
                }

                // Config remota existe — aplica no TOTAL_CONFIG local
                var json   = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                var remote = JsonSerializer.Deserialize<AppConfigRemoteDto>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (remote == null) return;

                AplicarNoTotalConfig(remote);
                Logger.Info($"[AppConfigSync] TOTAL_CONFIG atualizado do monitor — " +
                            $"endereço: \"{remote.EnderecoBackup}\" | dias: {remote.QtdDiasApagarBkp}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[AppConfigSync] Falha ao sincronizar (não crítico): {ex.Message}");
            }
        }

        // ── Obtém CNPJ normalizado (só dígitos) da tabela TOTAL_CLIENTE_INFO ──
        private string ObterCnpjNorm()
        {
            try
            {
                using var conn = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd  = new SqlCommand(SQL_CNPJ, conn) { CommandTimeout = 10 };
                var result = cmd.ExecuteScalar();
                var cnpj   = result?.ToString() ?? "";
                return new string(cnpj.Where(char.IsDigit).ToArray());
            }
            catch (Exception ex)
            {
                Logger.Warn($"[AppConfigSync] Não foi possível obter CNPJ (usando vazio): {ex.Message}");
                return "";
            }
        }

        // ── Lê TOTAL_CONFIG do banco de dados da aplicação ────────────
        private (string enderecoBackup, int qtdDias)? LerTotalConfig()
        {
            try
            {
                using var conn   = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd    = new SqlCommand(SQL_GET, conn) { CommandTimeout = 10 };
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                var endereco = reader.IsDBNull(0) ? "" : reader.GetString(0);
                var dias     = reader.IsDBNull(1) ? 30 : reader.GetInt32(1);
                return (endereco, dias);
            }
            catch { return null; }
        }

        // ── Aplica valores remotos no TOTAL_CONFIG local ──────────────
        private void AplicarNoTotalConfig(AppConfigRemoteDto remote)
        {
            try
            {
                using var conn = new SqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd  = new SqlCommand(SQL_UPDATE, conn) { CommandTimeout = 10 };
                cmd.Parameters.AddWithValue("@end",  remote.EnderecoBackup ?? "");
                cmd.Parameters.AddWithValue("@dias", remote.QtdDiasApagarBkp);
                cmd.ExecuteNonQuery();

                // Cria pasta se não existir (caminho absoluto e não-vazio)
                if (!string.IsNullOrWhiteSpace(remote.EnderecoBackup) &&
                    Path.IsPathRooted(remote.EnderecoBackup))
                {
                    try { Directory.CreateDirectory(remote.EnderecoBackup); }
                    catch { /* ignora falha de criação de pasta */ }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[AppConfigSync] Não foi possível aplicar no TOTAL_CONFIG: {ex.Message}");
            }
        }

        // ── Semeia o monitor com os valores locais de TOTAL_CONFIG ─────
        private void SemearMonitor(string url, string enderecoBackup, int qtdDias)
        {
            try
            {
                var payload = new
                {
                    clienteNome      = _cfg.MonitorCliente,
                    enderecoBackup,
                    qtdDiasApagarBkp = qtdDias
                };
                var body = JsonSerializer.Serialize(payload);
                using var putReq = new HttpRequestMessage(HttpMethod.Put, url)
                {
                    Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
                };
                putReq.Headers.Add("X-Api-Key", _cfg.MonitorApiKey);
                var r = _http.SendAsync(putReq).GetAwaiter().GetResult();
                if (!r.IsSuccessStatusCode)
                    Logger.Warn($"[AppConfigSync] Semeadura retornou HTTP {(int)r.StatusCode}.");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[AppConfigSync] Não foi possível semear monitor: {ex.Message}");
            }
        }
    }

    // ── DTO que espelha o JSON retornado por GET /api/appconfig ──────────────
    internal class AppConfigRemoteDto
    {
        public string   EnderecoBackup    { get; set; } = "";
        public int      QtdDiasApagarBkp  { get; set; } = 30;
        public DateTime UpdatedAt         { get; set; }
    }
}
