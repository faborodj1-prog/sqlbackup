# Implementação Futura — Estratégia FULL Recovery + Backup de LOG

Este documento descreve todos os ajustes necessários para implementar
a rotina de backup de LOG quando o banco ultrapassar o ThresholdSimpleGB.

**Status atual:** Sistema detecta tamanho e avalia Recovery Model.
Bancos < 30GB → SIMPLE (implementado).
Bancos >= 30GB → apenas registra no log, mantém diferencial (pendente).

---

## 1. SqlHelper.cs

Descomentar o método `BackupLog()` que já está no arquivo:

```csharp
public void BackupLog(string destino)
{
    Logger.Info($"Gerando LOG → {destino}");
    ExecutarNonQuery(
        $"BACKUP LOG [{_cfg.DbName}] TO DISK='{destino}' WITH INIT, STATS=10", 7200);
    Logger.Ok("LOG concluído.");
}
```

Adicionar também:
```csharp
public void SetRecoveryFull()
{
    ExecutarNonQuery($"ALTER DATABASE [{_cfg.DbName}] SET RECOVERY FULL WITH NO_WAIT");
    Logger.Info("[Estratégia] Recovery Model alterado para FULL.");
}
```

---

## 2. BackupEngine.cs

### 2a. Bloco futuro em AvaliarEstrategia() — banco >= threshold

Substituir o bloco comentado por:
```csharp
if (recovery != "FULL")
{
    _sql.SetRecoveryFull();
    // Força FULL imediato para estabelecer base da cadeia de log
    CriarNovoFull();
    Logger.Ok("[Estratégia] Banco agora em FULL. FULL gerado para iniciar cadeia de log.");
}
```

### 2b. BackupHoje() — decidir LOG vs DIFERENCIAL

Adicionar campo `_estrategia` na classe:
```csharp
private string _estrategia = "Simple"; // "Simple" | "Full"
```

Definir no AvaliarEstrategia():
```csharp
_estrategia = tamanhoGB >= _cfg.ThresholdSimpleGB ? "Full" : "Simple";
```

No método BackupHoje(), onde hoje chama BackupDiferencial(), trocar por:
```csharp
if (_estrategia == "Full")
    BackupLogTransacao();   // novo método
else
    BackupDiferencial();    // comportamento atual
```

### 2c. Novo método BackupLogTransacao()

```csharp
private void BackupLogTransacao()
{
    var pasta    = Path.Combine(_cfg.PastaBase, $"ciclo_{_hoje}");
    var arquivo  = $"{_cfg.DbName}_log_{DateTime.Now:ddMMyy_HHmm}.bak";
    var destino  = Path.Combine(pasta, arquivo);

    Directory.CreateDirectory(pasta);
    _sql.BackupLog(destino);
    _resumo = ResumoBackup.Ok($"Log concluído — {_cfg.DbName} | {arquivo}");
}
```

### 2d. Diferencial diário como âncora (opcional mas recomendado)

No modo FULL, gerar um diferencial uma vez por dia (ex: ao meio-dia)
para encurtar a cadeia de restauração:
```csharp
private bool DeveGerarDiferencialAncora()
{
    // Uma vez por dia no modo Full — reduz logs necessários na restauração
    if (_estrategia != "Full") return false;
    var marcador = Path.Combine(_cfg.PastaBase, $"ciclo_{_hoje}", $"ancora_{DateTime.Now:yyyyMMdd}.txt");
    if (File.Exists(marcador)) return false;
    File.WriteAllText(marcador, DateTime.Now.ToString());
    return DateTime.Now.Hour >= 12; // gera após o meio-dia
}
```

---

## 3. TelegramClient.cs

### 3a. Novo bloco de mensagem para tipo LOG

No método `MontarMensagem()`, adicionar reconhecimento do tipo:
```csharp
// Detecta tipo pelo nome do arquivo (food_log_... vs food_inc_...)
var tipoOp = mensagem.Contains("_log_") ? "Log de transação"
           : mensagem.Contains("_dif_") ? "Diferencial (âncora)"
           : "Diferencial";

sb.AppendLine($"  Tipo      : {tipoOp}");
```

### 3b. Mensagem de mudança de estratégia

Já implementada — o BackupEngine.cs chama `_telegram?.EnviarAlerta(...)` 
quando muda o Recovery Model. Para o banco >= threshold (futuro):
```csharp
_telegram?.EnviarAlerta(
    $"⚙️ Estratégia alterada — {_cfg.DbName}\n" +
    $"  Era   : SIMPLE\n" +
    $"  Agora : FULL + LOG\n" +
    $"  Motivo: banco {tamanhoGB:F1} GB >= threshold {_cfg.ThresholdSimpleGB} GB\n" +
    $"  Próximo ciclo: LOG a cada {_cfg.IntervalHoras}h");
```

---

## 4. StatusWriter.cs

Adicionar dois novos campos no `ultimo_status.json`:

```csharp
// No construtor: receber ou calcular estrategia e tipoOperacao
var status = new
{
    Estado          = estado,
    Mensagem        = mensagem,
    Banco           = _banco,
    Atualizado      = agora,
    ProximaExecucao = proximaExecucao,
    IntervalHoras   = _intervalHoras,
    Estrategia      = estrategia,    // "Simple" | "Full"
    TipoOperacao    = tipoOperacao,  // "Diferencial" | "Log" | "Full" | "MudancaEstrategia"
    LogPath         = _logPath,
    PastaBase       = _pastaBase,
};
```

O `UltimoStatus.cs` no SqlBackupTray também precisará desses dois campos:
```csharp
public string Estrategia   { get; set; } = "Simple";
public string TipoOperacao { get; set; } = "Diferencial";
```

---

## 5. Program_API.cs (servidor Render)

### 5a. Migration — adicionar colunas novas

No bloco de `ALTER TABLE ADD COLUMN IF NOT EXISTS`, adicionar:
```sql
ALTER TABLE "BackupLogs"
    ADD COLUMN IF NOT EXISTS "Estrategia"   TEXT DEFAULT 'Simple',
    ADD COLUMN IF NOT EXISTS "TipoOperacao" TEXT DEFAULT 'Diferencial';
```

### 5b. INSERT — incluir novos campos

```csharp
// Adicionar no INSERT:
"Estrategia", "TipoOperacao"
// e nos VALUES:
@Estrategia, @TipoOperacao
```

---

## 6. BackupLog.cs (model da API)

Adicionar dois campos:
```csharp
public string Estrategia   { get; set; } = "Simple";      // "Simple" | "Full"
public string TipoOperacao { get; set; } = "Diferencial"; // "Diferencial" | "Log" | "Full"
```

---

## 7. index.html (painel web)

### 7a. Função nr() — normalizar novos campos

```javascript
_estrategia: r.estrategia   ?? r.Estrategia   ?? 'Simple',
_tipoOp:     r.tipoOperacao ?? r.TipoOperacao ?? 'Diferencial',
```

### 7b. Badge de estratégia no card

Adicionar após o badge de status existente:
```javascript
const estrategiaBadge = n._estrategia === 'Full'
    ? '<span style="background:rgba(99,102,241,.15);color:#6366f1;..." >🔵 FULL+LOG</span>'
    : '<span style="...color:var(--muted)">⚪ SIMPLE</span>';
```

### 7c. Coluna "Tipo Op." na tabela de histórico

Na thead:
```html
<th>Tipo Op.</th>
```

Na linha de dados (renderHistorico):
```javascript
<td class="muted">${n._tipoOp ?? '—'}</td>
```

### 7d. Alerta de mudança de estratégia

No renderCards, se `_estrategia` mudou entre o registro atual e o anterior
do mesmo banco, adicionar classe `estrategia-mudou` no card com borda amarela.

---

## Ordem de implementação recomendada

1. SqlHelper.cs         — descomentar BackupLog() + adicionar SetRecoveryFull()
2. BackupConfig.cs      — já tem ThresholdSimpleGB (implementado)
3. BackupEngine.cs      — ativar bloco futuro + BackupLogTransacao() + âncora
4. StatusWriter.cs      — adicionar Estrategia + TipoOperacao
5. UltimoStatus.cs      — adicionar campos no DTO do Tray
6. TelegramClient.cs    — novo bloco de mensagem para LOG
7. BackupLog.cs         — adicionar campos no model
8. Program_API.cs       — migration + INSERT
9. index.html           — badge + coluna + alerta
