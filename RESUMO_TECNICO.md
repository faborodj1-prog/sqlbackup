# SqlBackup — Resumo Técnico para Claude Code

## Stack e Estrutura

**Linguagem:** C# (.NET 8, Windows Forms, win-x86 self-contained)  
**Banco alvo:** SQL Server Express / Standard / Enterprise  
**Banco do monitor:** PostgreSQL no Supabase (via Npgsql + Dapper)  
**Monitor web:** .NET 8 minimal API + HTML/CSS/JS vanilla  
**Alertas:** Telegram Bot API + API REST própria  
**Build:** `publicar.bat` — gera ZIP versionado `SqlBackup_vAAAAMMDD_HHMM.zip`

---

## Projetos e Arquivos

```
SqlBackup_v2/
├── SqlBackup/                     Motor de backup (3307 linhas)
│   ├── Program.cs                 Entry point — travas 1,2,3 + inicialização
│   ├── BackupEngine.cs            Lógica principal (1676 linhas)
│   ├── BackupConfig.cs            DTO de configuração (appsettings.json)
│   ├── SqlHelper.cs               Toda interação com SQL Server (1028 linhas)
│   ├── MonitorClient.cs           Envio de eventos para API do monitor
│   ├── SchedulerManager.cs        Criação/manutenção da tarefa agendada Windows
│   └── Logger.cs                  Log em arquivo com níveis INFO/OK/AVISO/ERRO
│
├── SqlBackupConfig/               Painel de configuração WinForms (3511 linhas)
│   ├── FormConfig.cs              Form principal — abas, salvar, NavegarParaCampo()
│   ├── ConfigValidator.cs         Validação inteligente (10 regras) + FormValidacao
│   ├── AppSettings.cs             DTO espelhado do BackupConfig para o painel
│   ├── TabConexao.cs              Aba 1 — conexão banco
│   ├── TabPastas.cs               Aba 2 — pastas e retenção
│   ├── TabAgendamento.cs          Aba 3 — intervalo, DiasFull, HoraFull, JanelaFull
│   ├── TabManutencao.cs           Aba 4 — DBCC, índices, thresholds
│   ├── TabMonitor.cs              Aba 5 — Telegram, API monitor
│   ├── TabTeste.cs                Aba 6 — teste manual e visualização de log
│   └── TabRestauracao.cs          Aba 7 — restauração de backups
│
├── SqlBackupMonitor/              API + painel web (1313 linhas)
│   └── SqlBackupMonitor/
│       ├── Program.cs             API minimal com endpoints REST
│       └── wwwroot/index.html     SPA com cards, gráfico, histórico (932 linhas)
│
├── SqlBackupTray/                 Ícone na bandeja do sistema
│   └── Program.cs                 Entry point do tray
│
├── publicar.bat                   Build script com versionamento por data/hora
└── manual.html                    Manual do usuário (fundo branco)
```

---

## BackupEngine.cs — Fluxo Principal

```
Executar()
  ├── AvaliarEstrategia()          Lê recovery_model_desc do SQL Server
  │     FULL  → _estrategia = "Full"   (faz LOG de transação)
  │     SIMPLE → _estrategia = "Simple" (faz Diferencial)
  │     NUNCA muda Recovery Model — apenas alerta
  │
  ├── CompactarCicloAnterior()     ZIP do ciclo fechado → pasta /zip
  │
  ├── BackupHoje()                 Decisão principal por execução
  │     ├── Se sem FULL local → verifica dia+hora → CriarNovoFull() ou aguarda
  │     ├── Se msdb = mesmo arquivo local → CriarIncremental()
  │     ├── Se msdb = LOG externo → CriarIncremental() [CORRIGIDO]
  │     ├── Se msdb = DIFF externo → CriarIncremental()
  │     └── Se msdb = FULL externo → QuebrarCiclo()
  │
  ├── CriarIncremental()
  │     FULL Recovery → BackupLogTransacao()
  │     SIMPLE        → BackupDiferencial()
  │
  ├── CriarNovoFull()              FULL completo com trava de espaço
  │
  ├── ReorganizarIndices()         REORGANIZE/REBUILD inteligente por edição
  │     Express/Standard → janela livre (conexões, CPU, queries)
  │     Enterprise       → REBUILD ONLINE sempre
  │
  └── DBCC, AvaliarMemoria(), LimpezaZips()
```

---

## Travas de Sistema (6 camadas)

| # | Nome | Arquivo | Descrição |
|---|------|---------|-----------|
| 1 | Mutex instância única | `Program.cs` | Encerra se já há instância rodando para o mesmo banco |
| 2 | Janela FULL silenciosa | `Program.cs` | Deriva `JanelaFull` de `HoraFull` se não configurado. FULL emergencial fora da janela → bloqueado sem alertas ao usuário |
| 3 | Espaço em disco (dupla) | `Program.cs` + `BackupEngine.CriarNovoFull()` | Verifica na entrada (1 GB mín.) e antes de cada FULL (banco × 1.15m) |
| 4 | Dia e hora do FULL | `BackupEngine.BackupHoje()` | FULL só executa se `DiasFull` contém o dia atual E hora dentro de `HoraFull ± IntervalHoras` |
| 5 | LOG não quebra ciclo | `BackupEngine.BackupHoje()` | `infoMsdb.IsLog` → `CriarIncremental()` — LOG externo não dispara `QuebrarCiclo()` |
| 6 | Recovery Model imutável | `BackupEngine.AvaliarEstrategia()` | Motor lê mas nunca escreve o Recovery Model. `ThresholdModificadoPercent` só alerta. `file_id = 1` evita falso positivo por log inflado |

---

## Validação Inteligente (ConfigValidator.cs)

**Fluxo:** `BtnSalvar_Click()` → `ConfigValidator.Validar(cfg)` → `FormValidacao` → clicar alerta → `FormClosed` → `NavegarParaCampo(nomeAba, nomeCampo)` → destaque vermelho piscante 5s + scroll + título do form alterado

| Regra | Nível | Gatilho |
|-------|-------|---------|
| R01 | ⛔ Bloqueio | DiasFull ∩ DiaSemanaDbcc ≠ ∅ |
| R02 | ⚠ Alerta | DiasFull ∩ DiaSemanaIndices ≠ ∅ |
| R03 | ⚠ Alerta | DBCC e Índices mesmo dia com < 3h intervalo |
| R04 | ⚠ Alerta | HoraFull e HoraDbcc mesmo dia com < 2h intervalo |
| R05 | ⚠ Alerta | `DiasFull.Count > 1` |
| R06 | ⚠ Alerta | HoraDbcc ou HoraIndices cai em múltiplo exato de IntervalHoras |
| R07 | ⚠ Alerta | Retenção efetiva < 14 dias |
| R08 | ⚠ Alerta | `ThresholdModificadoPercent` entre 1 e 69 |
| R09 | ⚠ Alerta | `JanelaFullInicio` ou `JanelaFullFim` vazios |
| R10 | Auto-fix | Limpa `HoraInicioCiclo` silenciosamente (campo obsoleto) |

**Navegação direta:** cada alerta tem botão "🔗 Ir para: [Aba] → [Campo]". Ao clicar, fecha o form, dispara `FormClosed`, seleciona a aba e executa `EncontrarTodosCampos()` recursivo → pinta `BackColor = FromArgb(90,20,20)` + pisca 3x via Timer → reseta após 5s.

**Campos com `Name` para busca:**
- `dtpHoraFull.Name = "HoraFull"` — TabAgendamento
- `chkDiasFull[].Name = "DiasFull"` — TabAgendamento
- `dtpJanelaInicio/Fim.Name = "JanelaFull"` — TabAgendamento
- `dtpHoraDbcc.Name = "HoraDbcc"` — TabManutencao
- `dtpHoraIndices.Name = "HoraIndices"` — TabManutencao
- `numThresholdModificado.Name = "ThresholdModificado"` — TabManutencao
- `numMaxCopias.Name = "MaxCopias"` — TabPastas

---

## Monitor Web (index.html — SPA vanilla)

**Fonte dos dados:** `/api/historico` e `/api/bancos` via `fetch()`  
**Campos da API:** PascalCase do PostgreSQL (`ClienteNome`, `BancoNome`, `TipoBackup`, `DataExecucao`...)  
**Função `nr(r)`:** normaliza PascalCase → `_nome`, `_banco`, `_estado`, `_dt`, `_key`, `_est`, `_op`  
**Função `norm(s)`:** lowercase + remove pontuação → chave de agrupamento por cliente

**Cards:**
- Colapsados por padrão (só nome + CNPJ + bolinha status)
- Clique → `onCardClick()` → `el.classList.add('open')` + `renderHistorico(filtrado)` + `carregarGrafico()`
- `renderCards()` restaura estado `open/selected/dimmed` após re-render via `querySelector('[data-key]')`
- Anomalias: `cicloAtrasado` → classe `ciclo-atrasado` (laranja pulsante) | erro → `anom-vermelho` (vermelho pulsante)
- CNPJ copiável: `copiarCnpj(event, cnpj)` → `navigator.clipboard.writeText()` + feedback ✓

**API PostgreSQL (Program.cs do Monitor):**
- `POST /evento` ou `POST /api/backup` — recebe eventos do motor
- `GET /api/historico` — lista BackupLogs com filtros
- `GET /api/bancos` — lista bancos distintos
- `GET /api/tamanho` — série temporal para o gráfico
- `GET /api/resumo` — não existe como endpoint — `carregarResumo()` deriva do histórico no JS
- **Connection string:** PostgreSQL Supabase com `?sslmode=require` via pooler IPv4 (`aws-1-sa-east-1.pooler.supabase.com:5432`)
- **Limpeza automática:** `pg_cron` agendado para 01h diário — `DELETE FROM "BackupLogs" WHERE "DataExecucao" < NOW() - INTERVAL '90 days'`

---

## appsettings.json — Campos Relevantes

```json
{
  "Backup": {
    "DbName": "food",
    "Instance": "localhost",
    "Porta": 1433,
    "Usuario": "...",
    "Senha": "...",
    "PastaBase": "C:\\Infototal\\Backup",
    "IntervalHoras": 3,
    "DiasFull": ["Segunda"],
    "HoraFull": "01:00",
    "JanelaFullInicio": "00:00",
    "JanelaFullFim": "05:00",
    "DiaSemanaDbcc": "Sábado",
    "HoraDbcc": "22:00",
    "DiaSemanaIndices": "Domingo",
    "HoraIndices": "03:00",
    "ThresholdFragmentacao": 20,
    "ThresholdRebuild": 40,
    "ThresholdSimpleGB": 30,
    "ThresholdModificadoPercent": 0,
    "ThresholdLogPercent": 150,
    "MaxCopias": 3,
    "MaxDiasZip": 5,
    "ReservaMemoriaPercent": 50,
    "MaxConexoesParaReorganize": 10,
    "MaxConexoesParaRebuild": 1,
    "MaxCpuParaIndices": 30,
    "TentativasIndices": 3,
    "MonitorAtivo": true,
    "MonitorUrl": "https://sqlbackup-monitor.onrender.com",
    "MonitorApiKey": "...",
    "TelegramAtivo": true,
    "TelegramToken": "...",
    "TelegramChatId": "..."
  }
}
```

---

## O que Falta / Pendências

### 🔴 Crítico — ainda não implementado

| Item | Descrição |
|------|-----------|
| **Trava DBCC + FULL simultâneo** | Não há verificação se DBCC está rodando antes de iniciar FULL. `OperacoesEmAndamento()` existe no SqlHelper mas só é chamado em um ponto — deveria ser chamado antes de qualquer operação pesada (FULL, DBCC, REBUILD) |
| **Trava horário comercial** | Não há bloqueio explícito de FULL entre 07h-22h além da `JanelaFull`. Se `JanelaFull` não estiver configurado E `HoraFull` for próximo de horário comercial, a derivação automática pode falhar |
| **Manual HTML** | O arquivo `manual.html` está no projeto mas com conteúdo desatualizado (fundo preto). A versão com fundo branco foi pedida mas o arquivo existente impediu a criação. Precisa sobrescrever |

### 🟠 Incompleto — implementado parcialmente

| Item | Descrição | Status |
|------|-----------|--------|
| **Cards do monitor web** | Expand/collapse funciona. Porém ao re-renderizar (auto-refresh a cada 2 min), o estado `open` é restaurado mas `dimmed/selected` pode não ser aplicado corretamente em todos os cenários | Parcial |
| **TabAgendamento JanelaFull** | Campos `dtpJanelaInicio` e `dtpJanelaFim` foram adicionados ao UI, mas pode haver conflito com o método `CriarLinha()` que existe em algumas abas mas não em outras | Verificar build |
| **Trava de índices Express** | Lógica de janela livre implementada (`MaxConexoesParaRebuild`, `MaxCpuParaIndices`). Porém `GetCpuUsoPercent()` usa `sys.dm_os_ring_buffers` que pode não estar disponível em Express — precisa testar |
| **Validação R06** | A regra detecta coincidência de horário mas a lógica de "múltiplo do intervalo" é frágil (tolerância de 10 min). Pode gerar falso positivo ou falso negativo dependendo do IntervalHoras |

### 🟡 Melhorias sugeridas — não solicitadas mas relevantes

| Item | Descrição |
|------|-----------|
| **Windows Auth** | `BackupConfig` só suporta SQL Auth. Em ambientes Enterprise é comum usar `Integrated Security=True` |
| **Multi-banco** | Sistema assume 1 banco por instalação (1 `appsettings.json`). Para múltiplos bancos no mesmo servidor, precisa de múltiplas instalações |
| **Retry no monitor** | `MonitorClient` tem timeout de 10s e faz 1 tentativa. Logs mostram "Falha ao enviar evento: timeout" com frequência no Render (cold start) |
| **VERIFYONLY diferencial** | `BackupDiferencial()` no SqlHelper tem `VERIFYONLY` implementado, mas o `BackupEngine` não chama em todos os fluxos — apenas no fluxo principal de ciclo |
| **Página de status pública** | Monitor web sem autenticação — qualquer pessoa com a URL vê todos os dados dos clientes |
| **Backup do appsettings** | Se o usuário errar e salvar uma config inválida, o JSON original é sobrescrito sem backup. Deveria salvar `appsettings.json.bak` antes de gravar |

---

## Bugs Conhecidos Corrigidos nesta Sessão

| Bug | Arquivo | Correção |
|-----|---------|----------|
| LOG externo disparava quebra de ciclo | `BackupEngine.BackupHoje()` | Adicionado `if (infoMsdb.IsLog) → CriarIncremental()` |
| `ThresholdModificadoPercent` incluía log no cálculo | `SqlHelper.GetPercentualModificado()` | Adicionado `WHERE file_id = 1` |
| Motor mudava Recovery Model automaticamente | `BackupEngine.AvaliarEstrategia()` | Reescrito — apenas alerta, nunca muda |
| FULL gerado fora do dia/hora planejado | `BackupEngine.BackupHoje()` | Adicionado `ehDiaDeFull && ehHoraFull` |
| `Simple` aparecia em banco FULL Recovery | `BackupEngine` + `SqlHelper` | Combinação dos 4 fixes acima |
| Tela de validação editava mas não gravava | `ConfigValidator.FormValidacao` | Removido — substituído por navegação direta ao campo |
| `tabs` variável local inacessível nos métodos | `FormConfig.cs` | Virou campo `private TabControl tabs` |
| `CriarLinha/CriarLabel` inexistentes em TabAgendamento | `TabAgendamento.cs` | Substituído por código inline com `FlowLayoutPanel` |
| Literais `double` incompatíveis com `decimal` | `BackupEngine.cs` + `Program.cs` | Adicionado sufixo `m` em `1.15m`, `1.0m`, `1_073_741_824m` |

---

## Configuração Recomendada para Produção (food)

```json
"DiasFull": ["Segunda"],
"HoraFull": "01:00",
"JanelaFullInicio": "00:00",
"JanelaFullFim": "05:00",
"DiaSemanaDbcc": "Sábado",
"HoraDbcc": "22:00",
"DiaSemanaIndices": "Domingo",
"HoraIndices": "03:00",
"ThresholdModificadoPercent": 0,
"MaxCopias": 3,
"IntervalHoras": 3
```

**Resultado:** FULL toda Segunda 01h → LOGs a cada 3h (Ter-Dom) → DBCC Sáb 22h → Índices Dom 03h → ~21 dias de histórico → zero sobreposição de operações pesadas.
