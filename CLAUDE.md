# SqlBackup — Manual Técnico (para Claude)

> Referência completa da arquitetura, lógica de negócio e arquivos críticos.
> Use este documento para retomar qualquer sessão de trabalho sem precisar reler o código.
> **Atualizado em: 2026-12-16 (v6 — release unificado SqlBackup + SqlXmlColetor; SqlXmlMonitor descontinuado)**

---

## 0. REGRA: Release de Nova Versão

**Sempre que uma nova versão for compilada/publicada (bump de versão em qualquer .csproj), o Claude Code DEVE perguntar ao usuário:**

> "Nova versão **X.X.X.X** pronta — subir release? (GitHub Release + ZIP + atualizar VERSAO_ATUAL no Render)"

Só executar o processo de release após confirmação explícita do usuário.

### Processo de release (executar na ordem):

> **SqlXmlColetor faz parte do mesmo release desde v2.0.0.8.** Sempre versionar e publicar os 4 projetos juntos.

1. **Bump de versão** nos 4 projetos:
   - `SqlBackup\SqlBackup.csproj` → `<Version>X.X.X.X</Version>`
   - `SqlBackupConfig\SqlBackupConfig.csproj` → `<Version>X.X.X.X</Version>`
   - `SqlBackupWorker\SqlBackupWorker.csproj` → `<Version>X.X.X.X</Version>`
   - `SqlBackupWorker\version.txt` → `X.X.X.X`
   - `SqlXmlColetor\SqlXmlColetor.csproj` → `<Version>X.X.X.X</Version>`
   - `SqlXmlColetor\version.txt` → `X.X.X.X`

> **Versão exibida no painel (VersaoMotor)** vem de `Assembly.GetName().Version` do SqlBackup.exe. Os .csproj NÃO podem ter `<AssemblyVersion>`/`<FileVersion>` fixos (ficaram travados em 2.0.0.6 até a 2.0.1.0): só `<Version>` — o resto deriva dele. Conferir após o publish: `(Get-Item dist\update\SqlBackup.exe).VersionInfo.FileVersion`.

2. **Publish** dos 4 projetos:
   ```
   dotnet publish SqlBackup\SqlBackup.csproj -c Release -r win-x86 --self-contained true -o dist\update
   dotnet publish SqlBackupWorker\SqlBackupWorker.csproj -c Release -r win-x86 --self-contained true -o dist\update
   dotnet publish SqlBackupConfig\SqlBackupConfig.csproj -c Release -r win-x86 --self-contained true -o dist\update
   dotnet publish SqlXmlColetor\SqlXmlColetor.csproj -c Release -r win-x86 --self-contained true -o dist\xmlcoletor
   ```

3. **Criar 2 ZIPs**:
   - `dist\sqlbackup-X.X.X.X.zip`: `SqlBackup.exe`, `SqlBackupWorker.exe`, `SqlBackupConfig.exe`, `updater.ps1`, `version.txt`
   - `dist\sqlxmlcoletor-X.X.X.X.zip`: `SqlXmlColetor.exe`, `updater.ps1`, `version.txt` (de `dist\xmlcoletor\`)
   (NÃO incluir `appsettings.json`, `.pdb` ou `.runtimeconfig.json`)

4. **GitHub Release** no repo `faborodj1-prog/sqlbackup-monitor` com **os dois ZIPs**:
   ```
   cd sqlbackup-monitor-clone
   gh release create vX.X.X.X \
     ..\SqlBackup\dist\sqlbackup-X.X.X.X.zip#sqlbackup-X.X.X.X.zip \
     ..\SqlBackup\dist\sqlxmlcoletor-X.X.X.X.zip#sqlxmlcoletor-X.X.X.X.zip \
     --title "SqlBackup vX.X.X.X" --notes "..."
   ```

5. **Variáveis de ambiente no Render** — atualizar manualmente:
   - `VERSAO_ATUAL`          = `X.X.X.X`
   - `UPDATE_URL`            = `https://github.com/faborodj1-prog/sqlbackup-monitor/releases/download/vX.X.X.X/sqlbackup-X.X.X.X.zip`
   - `VERSAO_COLETOR_ATUAL`  = `X.X.X.X`
   - `UPDATE_COLETOR_URL`    = `https://github.com/faborodj1-prog/sqlbackup-monitor/releases/download/vX.X.X.X/sqlxmlcoletor-X.X.X.X.zip`

6. **Monitor** — se houver mudanças em `Program.cs`, `BackupLog.cs` ou `index.html`:
   - Copiar para `sqlbackup-monitor-clone\...`
   - `git add` + `git commit` + `git push origin main`

### Recaptura única do histórico (Worker 2.0.1.2) e pausa

- `XmlSync.RecapturaUnica()`: na 1ª execução (chave `recaptura:v1` em `XmlSyncEstado`) zera as marcas d'água `NFC-e:maxId`/`NF-e:maxId` e a `revisao:v1`/`revisao:cursor`;
  o Worker relê o ERP e reenvia ao monitor só o que ele não tem (índice `/api/xml/indice`), 500 por rodada (`XmlSyncLimitePorRodada`). Instalação que já tinha marca d'água
  limita a janela a `XmlSyncRecapturaDias` (padrão 120) — o XML Coletor só busca desde a sua `DataInicio`, e o monitor tem banco limitado.
  Repetir: apagar `recaptura:v1`. O Coletor precisa estar ligado (baixa a cada 30 min) — o monitor apaga por retenção em até 24 h; use a pausa se for desligar a máquina.
- Pausa global: ver `/api/xml/pausa` (seção 7). Worker pausado não captura nem envia; estado guardado em `coleta:pausada`.

### Auto-update nos clientes SqlBackup

O `SqlBackupWorker.exe` verifica `GET {MonitorUrl}/api/versao` **uma vez por dia**.
Se a versão remota (`VERSAO_ATUAL`) for diferente da local (`version.txt`), baixa o ZIP de `UPDATE_URL`,
extrai em `update\` e executa `updater.ps1` que para o serviço, copia os arquivos e reinicia.
Arquivos preservados (nunca sobrescritos): `appsettings.json`, `sqlbackup_controle.db`, `update.log`.

### Auto-update do SqlXmlColetor

O `SqlXmlColetor.exe` verifica `GET {MonitorUrl}/api/versao-coletor` **uma vez por dia**.
`MonitorUrl` = mesmo SqlBackupMonitor. Env vars: `VERSAO_COLETOR_ATUAL` e `UPDATE_COLETOR_URL`.
Se versão remota != `version.txt` local, baixa ZIP, extrai em `update\`, executa `updater.ps1`.
O `updater.ps1` encerra o processo WinForms, copia os arquivos e reinicia o exe.
Banco local (`%AppData%\SqlXmlColetor\xmlcoletor.db`) fica em pasta separada — nunca afetado pelo update.

> **SqlXmlMonitor** (repo `faborodj1-prog/xmlmonitor`) foi **descontinuado**. Não fazer deploy.

---

## 1. Visão Geral

Sistema de backup automático para SQL Server em C# .NET 8, composto por 4 executáveis locais
e um monitor remoto hospedado no Render.com.

```
┌─────────────────────────────────────────────────────┐
│  Servidor do Cliente (Windows)                       │
│                                                      │
│  SqlBackupConfig.exe  ←→  appsettings.json           │
│         ↓ configura                                  │
│  SqlBackup.exe  (motor — executa o backup)           │
│         ↑ dispara via                                │
│  SqlBackupTray.exe    ← servidor com login           │
│  SqlBackupWorker.exe  ← servidor headless (serviço)  │
└────────────────┬────────────────────────────────────┘
                 │ POST /api/backup  (notificação)
                 │ GET  /api/config  (config remota)
                 ↓
┌─────────────────────────────────────────────────────┐
│  Monitor (Render.com)                                │
│  ASP.NET Core Minimal API + PostgreSQL (Supabase)    │
│  Dashboard: index.html (SPA vanilla JS)              │
└─────────────────────────────────────────────────────┘
```

---

## 2. Estrutura de Pastas

```
SqlBackup.sln
├── SqlBackup/                 ← motor de backup (biblioteca + exe)
│   ├── Program.cs             ← entry point: carrega config, chama engine
│   ├── BackupConfig.cs        ← modelo de configuração (appsettings.json)
│   ├── BackupEngine.cs        ← toda a lógica de backup (arquivo mais complexo)
│   ├── ConfigSync.cs          ← busca overrides de config no monitor remoto
│   ├── TelegramClient.cs      ← notificações Telegram + POST /api/backup
│   ├── MonitorClient.cs       ← eventos em tempo real para o monitor
│   ├── SqlHelper.cs           ← todos os comandos SQL (BackupFull, VerifyOnly, etc.)
│   ├── SchedulerManager.cs    ← gerencia tarefa no Windows Task Scheduler
│   ├── StatusWriter.cs        ← grava ultimo_status.json (lido pelo Tray)
│   ├── Logger.cs              ← log em arquivo + console
│   └── ZipHelper.cs           ← compactação de pastas de ciclo
│
├── SqlBackupConfig/           ← painel de configuração (WinForms)
│   ├── FormConfig.cs          ← formulário principal com abas + barra de conexão no topo
│   ├── ConfigService.cs       ← lê/grava appsettings.json (Newtonsoft com Replace)
│   ├── TabConexao.cs          ← aba: conexão SQL Server (event ConexaoTestada)
│   ├── TabBackup.cs           ← aba: pastas e configurações de backup
│   ├── TabAgendamento.cs      ← aba: horários + modo Tray/Serviço
│   ├── TabMonitor.cs          ← aba: Monitor Remoto + Telegram (pré-preenchida com padrões)
│   └── AppSettings.cs         ← modelo do appsettings.json
│
├── SqlBackupTray/             ← ícone na bandeja do sistema
│   ├── TrayApp.cs             ← NotifyIcon + menu de contexto
│   ├── Orquestrador/
│   │   ├── BackupOrquestrador.cs  ← loop de agendamento interno
│   │   └── ScheduleCalculator.cs  ← calcula próxima execução
│   └── Db/
│       └── BackupDb.cs        ← SQLite: estado do orquestrador
│
├── SqlBackupWorker/           ← serviço Windows headless
│   ├── Program.cs             ← UseWindowsService() + DI
│   ├── BackupWorker.cs        ← BackgroundService: loop de 60s
│   └── WorkerDb.cs            ← SQLite: espelho do BackupDb.cs
│
└── SqlBackupMonitor/          ← monitor remoto (Render)
    ├── SqlBackupMonitor/
    │   ├── Program.cs         ← Minimal API: todos os endpoints
    │   ├── Models/
    │   │   └── BackupLog.cs   ← modelo principal (BackupLogs table)
    │   └── wwwroot/
    │       └── index.html     ← dashboard SPA (HTML + CSS + JS vanilla)
    ├── Dockerfile             ← build para Render
    └── render.yaml            ← configuração do serviço Render
```

> **IMPORTANTE — Deploy do Monitor:**
> O repositório git do monitor NÃO está dentro da solução.
> - Fonte (solução): `H:\Projetos\Backup-C\SqlBackup\SqlBackupMonitor\SqlBackupMonitor\wwwroot\index.html`
> - Clone git: `H:\Projetos\Backup-C\sqlbackup-monitor-clone\SqlBackupMonitor\SqlBackupMonitor\wwwroot\index.html`
> - Sempre copiar o arquivo da solução para o clone, commitar e fazer push.

---

## 2b. Alinhamento Temporal dos Incrementais

Os disparos incrementais são **alinhados ao `HoraFull`** — não calculados como "agora + N horas".

**Algoritmo (`ProximoSlotAlinhado`):**
```
âncora = dia_atual.Date + HoraFull   (se > agora, usa ontem)
n      = floor((agora - âncora) / intervalHoras)
próximo = âncora + (n + 1) × intervalHoras
```

**Exemplo:** HoraFull=02:00, interval=2h → slots: 02:00, 04:00, 06:00, 08:00, 10:00 …
- Se o motor termina às 09:48 → próximo slot = **10:00** (não 11:48)
- Se o motor termina às 10:01 → próximo slot = **12:00**

**Arquivos alterados:**

| Arquivo | O que faz |
|---|---|
| `ScheduleCalculator.cs` | `ProximoSlotAlinhado()` (método `internal static`) + `Calcular()` aceita `ultimaExecucaoFull` |
| `BackupOrquestrador.cs` | Grava âncora FULL + usa `_db.LerUltimaExecucaoFull()?.TimeOfDay` como âncora |
| `BackupWorker.cs` | Mesmo comportamento + `ProximoSlotAlinhado()` local |
| `SchedulerManager.cs` | `/st HoraFull` adicionado em `CriarTarefa()` + `IntervalCorreto()` verifica hora de início |
| `WorkerDb.cs` / `BackupDb.cs` | Coluna `UltimaExecucaoFull TEXT` + `SalvarUltimaExecucaoFull()` + `LerUltimaExecucaoFull()` |

**Âncora ao FULL real:**
Quando o motor completa um FULL, o Worker/Tray grava o instante real no SQLite (`UltimaExecucaoFull`).
Nos cálculos de próximo slot, essa hora substitui o `HoraFull` do config como âncora.
Fallback: se nunca houve FULL registrado, usa `HoraFull` do config.

```
FULL rodou às 14:03 → âncora = 14:03
Próximos slots (interval=2h): 16:03 → 18:03 → 20:03 → 22:03…
Próximo FULL (agenda: Seg 01:00) → nova âncora = 01:05
Slots subsequentes: 03:05 → 05:05 → 07:05…
```

**Task Scheduler:** `IntervalCorreto()` também verifica a linha "Hora de Início" / "Start Time" do schtasks.
Se a hora estiver errada (tarefa criada antes do alinhamento), a tarefa é recriada automaticamente na próxima execução.

---

## 2c. Worker como Único Agente (modo Serviço)

`SqlBackupWorker.exe` é o único orquestrador suportado. `SqlBackupTray.exe` foi descontinuado.

**O que mudou:**
- `TabAgendamento.cs` — removida a opção "Tray", exibe apenas o painel de Serviço Windows
- `TabAgendamento.Salvar()` — sempre grava `ModoExecucao = "Servico"`
- Botão "Executar Agora" agora aparece no painel do Serviço (disparo manual do motor)
- Instalação do serviço: botão "⬇ Instalar Serviço" registra via `sc.exe` sem CMD visível
- Sequência de instalação: 1) Configurar via `SqlBackupConfig.exe` → 2) Clicar "Instalar Serviço" → pronto

---

## 2d. SqlBackupConfig — Comportamentos Importantes

### Bug crítico corrigido: Newtonsoft acumulando listas (ConfigService.cs)

`ConfigService.Carregar()` usa `ObjectCreationHandling.Replace` para desserializar o JSON.

**Por que é necessário**: Newtonsoft com o padrão `Auto` acumula os itens do JSON *por cima* dos valores
default já definidos no construtor de `AppSettings`. Ex: `DiasFull` tem `["Terça","Quinta"]` como default;
ao ler um JSON com `["Segunda"]`, o resultado seria `["Terça","Quinta","Segunda"]` em vez de `["Segunda"]`.
Com `Replace`, a lista do JSON *substitui* a default.

```csharp
return JsonConvert.DeserializeObject<AppSettings>(json,
    new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })
    ?? new AppSettings();
```

**Sintoma que revelou o bug**: ao abrir o SqlBackupConfig.exe, todos os dias de FULL apareciam marcados
independente do que estava gravado no JSON.

### Auto-conexão ao abrir (FormConfig.cs + TabConexao.cs)

Ao abrir o `SqlBackupConfig.exe`, se houver credenciais configuradas no `appsettings.json`:
1. `CarregarDados()` chama `tabConexao.TestarConexaoAuto()` em background
2. O teste busca `@@VERSION` e `TOTAL_CLIENTE_INFO` (CNPJ, razão social)
3. O evento `ConexaoTestada(bool ok, string versaoSQL, string clienteInfo)` é disparado
4. `FormConfig.AtualizarBarraConexao()` pinta a barra de info no topo do form:
   - Verde: versão SQL resumida + CNPJ + nome da empresa
   - Vermelho: mensagem de falha de conexão
   - Âmbar: quando não há config de conexão ainda

A barra (`_painelConexao`) tem 28px de altura, dock Top, adicionada **por último** em `Controls.Add()`
para que o WinForms a encaixe no topo (controles adicionados por último com `DockStyle.Top` têm prioridade).

### Pre-fill de padrões (TabMonitor.cs)

Na primeira instalação (campos Telegram/Monitor vazios no JSON), a aba "Monitor Remoto" pré-preenche:
- Token Telegram: `8703172166:AAHkSbFjPFcoSHvOZZDDNNWI1R7T_FEAeV0`
- Chat ID: `1153152092`
- Monitor URL: `https://sqlbackup-monitor.onrender.com`
- API Key: `backup@2026!`
- Checkboxes Telegram e Monitor marcados como ativos

Esses valores são editáveis — servem apenas para agilizar a configuração inicial.

---

## 2e. XML Coletor (ex-"SqlXml Coletor") — Pesquisa e Relatórios

> **Nome**: só o nome *visível* mudou para **XML Coletor** (janela, bandeja, painel web, Product/AssemblyTitle).
> O executável continua `SqlXmlColetor.exe`, a pasta `%AppData%\SqlXmlColetor`, o mutex e a chave de autostart — o auto-update
> (`updater.ps1`, ZIP `sqlxmlcoletor-X.X.X.X.zip`) depende desses nomes. NÃO renomear o exe sem migrar o updater.

**CNPJ do cliente sempre só com dígitos** (`ColetorDb.Digitos`). Antes, `Clientes` recebia o CNPJ formatado (lista do monitor) e,
em paralelo, só dígitos (vindo dos XMLs) → clientes duplicados no seletor. `NormalizarCnpjs()` roda no `Inicializar()`
(mescla/apaga duplicatas em `Clientes`/`ClienteConfig` e normaliza `Xmls.ClienteCNPJ`); `UpsertXml` e
`SincronizarClientesExternos` já gravam normalizado.

**Pesquisa** (painel web `fBusca`, aba Documentos WinForms, página de Relatórios): casa nome/CNPJ do **cliente OU do emissor**,
sem acento/caixa (função SQLite `norm()`). `ColetorDb.ListarClientesComEmissores(busca)` → endpoint `/api/busca?q=`.
Regras: cliente casou → todos os emissores dele; só um emissor casou → apenas esse(s). Cliente com **um único emissor** vem
com o emissor já selecionado (filtro some, vira etiqueta "Emissor único"). JS compartilhado: `criarBusca()` em
`LocalWebServer.Relatorios.cs` (escolha manual do usuário permanece; seleção automática da pesquisa é desfeita ao limpar).

**Ordenação por cabeçalho**: clique em qualquer coluna (A-Z / Z-A, sem acento/caixa; número, data e valor ordenam como tal). Painel web: no servidor (`Ordenar()` em `LocalWebServer.cs`, params `sort`/`dir` de `/api/xmls`) para valer em todas as páginas. Abas Documentos e Clientes (WinForms): `OrdenarPor()` / `Recarregar()`; a aba Documentos ordena a própria lista `_resultados` para manter o vínculo linha→registro dos botões de baixar.

**Data do XML baixado** (`Xmls.XmlBaixadoEm`): a listagem do monitor (`/api/xmls`) NÃO traz o arquivo xml — ele só sai por `/api/xmls/{chave}/download`
(cabeçalho `X-Admin-Password`; se o monitor não tem `ADMIN_PASSWORD`, só aceita o cabeçalho vazio — o Coletor tenta a senha e depois vazio). O Coletor baixa o arquivo de cada
documento (6 em paralelo, `GravarLoteAsync`) e só então grava `XmlBaixadoEm` (1ª vez, não muda). Documento sem arquivo fica com a data vazia ("sem arquivo") e é tentado de novo
a cada coleta. Coluna "XML baixado em" + filtro de/até + filtro "Arquivo XML: Baixado/Sem arquivo" (painel web: `coletaDe`/`coletaAte`/`arquivo`; aba Documentos). `ColetadoEm`
(1ª vez que a linha entrou) não é mais exibido. **O banco local do Coletor NUNCA apaga documentos** — a retenção ("dias para apagar") vale só para o monitor online.
O upsert nunca apaga um XML já gravado quando a listagem vem sem o arquivo.

**Relatórios** (`http://localhost:5100/relatorios`, botão "📊 Relatórios" no painel e na aba Documentos): modelo do sistema
Infototal — Analítico, Sintético, Dia a Dia, Dia a Dia Sintético, Agrupado por Item. Saídas: tela, impressão, **PDF** (PDFsharp-GDI),
**Excel** (.xlsx escrito à mão, sem dependência; números reais). Arquitetura em `SqlXmlColetor\Relatorios\`:

| Arquivo | Papel |
|---|---|
| `DocFiscal.cs` | `NfeParser.Ler(XmlRecord)` — itens, CFOP, CST/CSOSN, pagamentos (troco sai do dinheiro), destinatário |
| `RelatorioModelo.cs` | blocos neutros (`RCabecalho/RSecao/RPares/RTabela/RNota`) — o relatório é montado UMA vez |
| `RelatorioBuilder.cs` | filtros + os 5 relatórios; 1 seção por **emitente** (como rodar o relatório de cada empresa) |
| `RenderHtml.cs` / `RenderPdf.cs` / `RenderXlsx.cs` | desenham os blocos |

Regras de negócio: Total Geral = Normal + Cancelado; canceladas aparecem como `cancelamento` nos itens e em "Cancelados" no
sintético; **inutilizadas ficam de fora**; Formas de Pagamento e "total por CFOP" só de NFC-e/itens **não cancelados**;
docs sem XML local ficam fora e geram aviso. Filtros: período, cliente, pesquisa, destinatário, modelo, intervalo e emitente
por NFC-e/NF-e. Não há "Usuário" (não vem no XML) nem S@T (descontinuado).

---

## 3. BackupConfig — Campos Críticos

```csharp
// Conexão
DbName, Instance, Porta, Usuario, Senha

// Pastas
PastaBase        // ex: C:\Infototal\Backup
PastaZip         // PastaBase\zip   (gerado automaticamente)
PastaLogs        // PastaBase\logs

// Agendamento FULL
DiasFull         // List<string>: ["Segunda","Quinta"]
HoraFull         // "01:00"
JanelaFullInicio // "00:30" — janela segura para FULL emergencial
JanelaFullFim    // "03:00"

// Agendamento incremental
DiasIncremental  // List<string>: [] = todos os dias
IntervalHoras    // 2 = a cada 2 horas

// Manutenção
DiaSemanaDbcc    // "Sábado"
HoraDbcc         // "23:00"
DiaSemanaIndices // "Domingo"
HoraIndices      // "02:00"

// Modo de execução
ModoExecucao     // "Agendador" | "Tray" | "Servico"
ServiceName      // "SqlBackupService"

// Thresholds (0 = desativado)
ThresholdSimpleGB         // alerta para FULL+LOG por tamanho
ThresholdModificadoPercent // alerta para FULL+LOG por escrita
ThresholdLogPercent       // shrink se log > dados × N%
ReservaMemoriaPercent     // max server memory = RAM × N%
AlertaEspacoLivreGB       // alerta disco
AlertaLogsCicloGB         // alerta logs acumulados em modo FULL
EspacoMinimoGB            // aborta backup se livre < N GB

// Retenção
MaxDiasZip        // 5 dias de ZIPs
MaxDiasAnteriores // 10 dias de busca do ciclo anterior

// Notificações
TelegramAtivo, TelegramToken, TelegramChatId
MonitorAtivo, MonitorUrl, MonitorApiKey, MonitorCliente
```

---

## 4. BackupEngine — Lógica Central

### 4.1 Fluxo de execução (método `Executar`)

```
1. CalcularDiaLogico()         → define _hoje (ddMMyyyy)
2. ConfigSync.SincronizarSeAtualizado() → overrides remotos + persiste em appsettings.json
3. MonitorClient.EnviarIniciado()
4. VerificarEspacoDisco()      → aborta se livre < EspacoMinimoGB
5. AvaliarEstrategia()         → SIMPLE (diferencial) vs FULL (log)
6. DeveRodarDbcc() → VerificarIntegridade()
7. CompactarDiaAnterior()      → fecha ciclo anterior em ZIP
8. BackupHoje()                → FULL ou incremental do ciclo atual
9. DeveRodarIndices() → ReorganizarIndices()
10. ZipHelper.LimparAntigos()
11. Notifica Telegram + Monitor
```

### 4.2 Dia Lógico (método `CalcularDiaLogico`)

O ciclo NÃO usa data corrida. Usa o último dia de FULL cuja HoraFull já passou.

```
Varre de hoje para trás (máx 60 dias):
  - É dia de FULL? → HoraFull já passou? → este é o início do ciclo
```

Resultado: `_hoje = "ddMMyyyy"` da data do último FULL executado.

### 4.3 Bootstrap e Garantia de Continuidade

**Caso A — Ciclo vazio E nenhum FULL em lugar nenhum** (primeira instalação):
- Mesmo dia de FULL, mas HoraFull não chegou → aguarda (evita 2 FULLs no mesmo dia)
- Qualquer outro caso → FULL imediato

**Caso B — Ciclo vazio MAS existe FULL em outro ciclo** (DiasFull mudou, PastaBase mudou):
Garantia de continuidade em 3 níveis (método `BackupHoje`, bloco `[Segurança]`):

| Condição | Ação |
|---|---|
| FULL no msdb, ≤ MaxDiasBusca dias | Diferencial transitório imediato — sem perda de cobertura |
| FULL no msdb, > MaxDiasBusca dias | FULL de segurança imediato — reinicia com base válida |
| Sem FULL no msdb (arquivo copiado manualmente) | FULL de segurança imediato |
| Qualquer dos acima + hoje é dia de FULL + antes da HoraFull | Aguarda HoraFull para evitar FULL duplo |

`TemFullLocalEmQualquerLugar()` verifica:
- `PastaBase\**\*_full_*.bak`
- `PastaBase\zip\*.zip`

### 4.4 LimparBaksDaCiclo — Limpeza antes do FULL de segurança

**CRÍTICO**: antes de criar um FULL de segurança, o método `LimparBaksDaCiclo(pasta)` remove
todos os `*.bak` da pasta do ciclo atual. Isso evita incrementais órfãos (p01, p02 stale que
fariam o próximo incremental ser p03 em vez de p01).

```csharp
private void LimparBaksDaCiclo(string pasta)
{
    // Deleta todos *.bak da pasta antes do FULL de segurança
    // Falha silenciosa por arquivo: continua mesmo se um arquivo estiver bloqueado
}
```

Equivale ao `del /Q "%PASTA_HOJE%\*"` que o BAT original fazia antes de recriar o FULL.

### 4.5 Quebra de Ciclo

Detectada quando `msdb` registra um FULL mais recente que o arquivo local (por data ou LSN).
Fluxo:
1. Compacta pasta atual como `quebra_DDMMYYYY.zip`
2. Recria pasta limpa
3. Copia ou sincroniza o FULL externo como nova base

### 4.6 RESTORE VERIFYONLY

Executado automaticamente dentro de `SqlHelper.BackupFull()`, `BackupDiferencial()` e `BackupLog()`.
Se falhar, lança exceção → backup marcado como Erro.

```sql
RESTORE VERIFYONLY FROM DISK='path' WITH CHECKSUM
```

### 4.7 Estratégia adaptativa

| Recovery Model SQL Server | Estratégia | Tipo de backup incremental |
|---|---|---|
| SIMPLE | Simple | Diferencial |
| FULL ou BULK_LOGGED | Full | LOG de transação |

O motor NUNCA muda o Recovery Model automaticamente. Apenas envia alerta quando thresholds são atingidos.

---

## 5. ConfigSync — Config Remota

**Arquivo**: `SqlBackup/ConfigSync.cs`

**Fluxo completo**:
1. `ObterCnpjNorm()` — consulta `TOTAL_CLIENTE_INFO` no SQL Server, extrai só os dígitos do CNPJ
2. `GET /api/config/{cnpjNorm}/{banco}` com header `X-Api-Key`
3. Se 404 → sem config remota → usa local integralmente
4. Se 200 → `AplicarRemoto(remote)` aplica campos não-sensíveis no `BackupConfig` em memória
5. **`PersistirNoJson()`** → persiste os campos sincronizados no `appsettings.json` local

**Por que persiste no JSON?** Garante que:
- A config remota sobreviva a restarts do motor
- Fique visível no `SqlBackupConfig.exe`
- Seja usada mesmo se o monitor estiver offline na próxima execução

**`PersistirNoJson()`** usa `System.Text.Json.Nodes.JsonNode` para atualização parcial:
- Lê o JSON, navega até o nó `"Backup"`, atualiza apenas os 19 campos sincronizáveis
- NUNCA toca `Senha`, `ConnectionString`, `TelegramToken`, `MonitorApiKey` ou qualquer outro campo sensível
- Falha silenciosa — nunca interrompe o backup

**Campos sincronizados** (sem credenciais):
`DiasFull, HoraFull, DiasIncremental, IntervalHoras, JanelaFullInicio, JanelaFullFim,
DiaSemanaDbcc, HoraDbcc, DiaSemanaIndices, HoraIndices,
ThresholdSimpleGB, ThresholdModificadoPercent, ThresholdLogPercent,
ReservaMemoriaPercent, AlertaEspacoLivreGB, AlertaLogsCicloGB, EspacoMinimoGB,
MaxDiasZip, MaxDiasAnteriores`

**Campos nunca sincronizados**: `Senha, TelegramToken, MonitorApiKey, ConnectionString, Usuario`

---

## 6. TelegramClient — DrivesJson (todos os discos)

**Arquivo**: `SqlBackup/TelegramClient.cs`

O motor coleta todos os drives fixos (`DriveType.Fixed`) do servidor via `ObterDrivesJson()`:

```csharp
// Retorna JSON compacto de todos os discos fixos prontos
// ex: [{"l":"C:","livre":50.1,"total":200.0},{"l":"D:","livre":120.3,"total":500.0}]
private string ObterDrivesJson() { ... }
```

- `drivesJson` é passado como parâmetro para `EnviarMonitorAsync(livreGB, totalGB, drivesJson)`
- Enviado no payload JSON como campo `DrivesJson`
- Armazenado em `BackupLogs.DrivesJson` (TEXT no PostgreSQL)
- O dashboard exibe cada drive com código de cor: verde (<80% cheio), laranja (80–90%), vermelho (≥90%)
- Registros antigos (sem `DrivesJson`) fazem fallback para o par `EspacoLivreGB`/`EspacoTotalGB`

---

## 7. Monitor (Render) — Endpoints

| Método | Rota | Auth | Descrição |
|---|---|---|---|
| POST | `/api/backup` | X-Api-Key | Grava evento de backup |
| POST | `/evento` | X-Api-Key | Evento em tempo real |
| GET | `/api/historico` | público | Histórico filtrado |
| GET | `/api/resumo` | público | Último registro por banco |
| GET | `/api/tamanho` | público | Série temporal para gráfico |
| GET | `/api/bancos` | público | Lista de bancos únicos |
| GET | `/api/alertas` | público | Últimos erros/alertas |
| GET | `/api/stats` | público | Contadores por banco |
| GET | `/api/shrinks` | público | Histórico de shrinks |
| GET | `/api/memoria` | público | Histórico de memória |
| GET | `/api/clientes` | público | Clientes distintos dos BackupLogs (cnpjNorm, nome, bancosCount, temConfig) |
| GET | `/api/config` | público | Clientes com config remota (de BackupConfigs) |
| GET | `/api/config/{cnpjNorm}/{banco}` | X-Api-Key | Config remota de um banco |
| PUT | `/api/config/{cnpjNorm}/{banco}` | público | Salva/atualiza config remota |
| DELETE | `/api/config/{cnpjNorm}/{banco}` | público | Remove config remota |
| GET | `/api/versao` | público | Versão disponível para auto-update (`{versao, url}`) — env vars `VERSAO_ATUAL` e `UPDATE_URL` |
| GET/PUT | `/api/xml/pausa` | X-Admin-Password | Pausa global da coleta de XML (`{pausado}`); comandada pelo XML Coletor. Workers leem `pausado` em `GET /api/xml/config` e, pausados, não capturam nem enviam (último estado fica em `XmlSyncEstado coleta:pausada`; sem resposta do monitor = mantém o último estado). Pausado, o monitor também não apaga por retenção. Colunas `XmlsConfig.ColetaPausada/PausadaEm` |

---

## 8. Banco de Dados

### 8.1 PostgreSQL (Render/Supabase)

**Tabela `BackupLogs`**: um registro por execução do motor.

Campos principais: `Id, DataExecucao, ClienteNome, ClienteCNPJ, BancoNome, TipoBackup (OK|Erro|Alerta),
Status, NomeArquivo, Ciclo, Servidor, Edicao, Versao, Recovery,
TamanhoDadosGB, TamanhoLogGB, PercentualExpress, StatusLimite,
IntervalHoras, ProximaExecucao, Estrategia, TipoOperacao,
DiasFull, HoraFull, DiasIncremental, JanelaFullInicio, JanelaFullFim,
DiaSemanaDbcc, HoraDbcc, DiaSemanaIndices, HoraIndices,
EspacoLivreGB, EspacoTotalGB,
DrivesJson`    ← JSON de todos os drives fixos: [{"l":"C:","livre":50.1,"total":200.0}]

**Valores válidos de `TipoOperacao`** (campo central para filtros e ícones no dashboard):

| Valor | Quando é gerado |
|---|---|
| `Full` | Backup FULL concluído |
| `Diferencial` | Backup incremental (diferencial) |
| `Diferencial (âncora)` | Diferencial final antes de compactar ciclo |
| `Log` | Backup de log de transação (modo Full+Log) |
| `DbccOk` | DBCC CHECKDB concluído — banco íntegro |
| `CorrupcaoDetectada` | DBCC detectou corrupção → card vermelho pulsante ☠ |
| `IndicesOk` | Reorganização de índices concluída |
| `RebuildAdiado` | REBUILD não encontrou janela livre — REORGANIZE como fallback |
| `ShrinkLog` | Log encolhido (threshold atingido) |
| `ShrinkLogFalhou` | Tentativa de shrink falhou |
| `AjusteMemoria` | Max Server Memory ajustado |
| `PressaoMemoria` | PLE baixo — pressão de memória detectada |
| `MudancaParaSimple` | Recovery Model alterado para SIMPLE |
| `MudancaParaFull` | Recovery Model alterado para FULL |
| `DiscoInsuficiente` | Espaço insuficiente — backup abortado |
| `DiscoAlerta` | Espaço em disco baixo — alerta preventivo |

**Tabela `BackupConfigs`**: uma linha por cliente+banco com config remota.

Campos: `ClienteCNPJ (TEXT), ClienteNome (TEXT), BancoNome (TEXT), ConfigJson (TEXT), UpdatedAt (TIMESTAMPTZ)`
PK composta: `(ClienteCNPJ, BancoNome)` — `ClienteCNPJ` = CNPJ só com dígitos (normalizado)
Migration automática: se a tabela existir sem `ClienteCNPJ`, é recriada automaticamente no startup.

> **Migrations**: toda coluna nova em `BackupLogs` precisa de `ADD COLUMN IF NOT EXISTS` no `Program.cs`
> do monitor. A migration roda automaticamente no startup do Render.

### 8.2 SQLite local (Tray e Worker)

Arquivo: `PastaBase\sqlbackup_controle.db`

Tabela `OrchestratorState` (1 linha): `ProximaExecucao, UltimaExecucao, UltimoStatus, EstaRodando`

Tabela `Execucoes`: histórico das últimas 15 dias de execuções.

---

## 9. Estrutura de Pastas do Backup (no servidor cliente)

```
PastaBase\                          ex: C:\Infototal\Backup
  ciclo_ddMMyyyy\                   ← pasta do ciclo ativo
    banco_full_ddMMyyyy.bak         ← FULL do ciclo
    banco_inc_p01.bak               ← 1º incremental
    banco_inc_p02.bak               ← 2º incremental
    banco_log_p01.bak               ← LOG (modo FULL+LOG)
    banco_final_ddMMYYHHmm.bak      ← diferencial final antes de compactar
    estrategia.txt                  ← documentação da estratégia
    rotinaquebrada.txt              ← marcador de ciclo quebrado
  zip\
    ddMMyyyy.zip                    ← ciclo compactado normal
    quebra_ddMMyyyy.zip             ← ciclo com quebra detectada
  backup_salvo\                     ← cópias em caso de corrupção
  logs\                             ← logs de texto por data
  ultimo_status.json                ← status lido pelo Tray
  sqlbackup_controle.db             ← SQLite do orquestrador
```

---

## 10. Variáveis de Ambiente (Render)

| Variável | Descrição |
|---|---|
| `DATABASE_URL` | Connection string PostgreSQL (formato `postgres://...`) |
| `API_KEY` | Chave usada pelo SqlBackup.exe para POST /api/backup |
| `ADMIN_PASSWORD` | Senha do painel de config remota (⚙ Config no dashboard) |

---

## 11. Deploy

### Monitor (Render)
1. Editar arquivo em `SqlBackup\SqlBackupMonitor\SqlBackupMonitor\wwwroot\index.html` (ou `Program.cs`, `BackupLog.cs`)
2. Copiar para o clone git: `sqlbackup-monitor-clone\SqlBackupMonitor\SqlBackupMonitor\wwwroot\`
3. `git add` + `git commit` + `git push origin main` no diretório `sqlbackup-monitor-clone`
4. Render detecta automaticamente e rebuilda via `Dockerfile`
5. Migration automática roda no startup do `Program.cs`

> **Atenção**: `publicar.bat` pode falhar no PowerShell por caracteres Unicode (──).
> Use `dotnet publish` e cópia manual se necessário.

### Clientes (servidores de backup)
1. Rodar `publicar.bat` na raiz da solução (ou `dotnet publish` manual)
2. Copiar `dist\motor\` para `C:\Infototal\SqlBackup\` no servidor
3. Configurar via `SqlBackupConfig.exe`

---

## 12. Dashboard (index.html) — Funções Importantes

| Função JS | Descrição |
|---|---|
| `nr(r)` | Normaliza registro bruto do PostgreSQL para o formato do card. Inclui `_drives` (array de discos). |
| `getDiasSelecionados(containerId)` | Retorna array com os dias selecionados no container de botões indicado. Default: `'adminDiasFull'`. |
| `setDiasSelecionados(dias, containerId)` | Marca os botões do container que correspondem ao array `dias`. Default: `'adminDiasFull'`. |
| `preencherFormAdmin(cfg)` | Preenche o formulário de config remota com um objeto de configuração. Inclui DiasFull e DiasIncremental. |
| `coletarFormAdmin()` | Lê todos os campos do form e retorna objeto para o PUT. `diasIncremental` vem de `getDiasSelecionados('adminDiasIncremental')`. |
| `carregarConfigAdmin(banco)` | Carrega config remota do servidor. Se 404, pré-preenche com `configDoUltimoLog()`. |
| `configDoUltimoLog(cnpjNorm, banco)` | Busca o último log do banco em `todosHistorico` e mapeia campos de agendamento para o form. DiasFull e DiasIncremental vêm como CSV no log → converte para array. |
| `validarConflitosConfig()` | Detecta conflitos entre FULL, DBCC e Índices. Retorna `{ criticos[], avisos[] }`. |
| `salvarConfigAdmin()` | Chama `validarConflitosConfig()` antes do PUT. Críticos bloqueiam; avisos alertam (âmbar) mas permitem salvar. |
| `mostrarAdminMsg(txt, tipo)` | Exibe mensagem no `#adminMsg` com auto-clear em 5s. Tipos: `ok`, `err`, `info`, `warn`. |
| `ultimoEventoMaint(banco, tipos)` | Filtra `todosHistorico` pelo banco e lista de TipoOperacao; retorna o registro mais recente. Usado no card para "Último DBCC" e "Último Índices". |
| `calcProximoEvento(diaSemana, hora)` | Calcula a próxima ocorrência de um dia+hora da semana (ex: "Sábado", "23:00"). Usado no card para "Próximo DBCC/Índices". |

### Containers de dias no form admin

| ID | Campo |
|---|---|
| `#adminDiasFull` | Dias do FULL |
| `#adminDiasIncremental` | Dias do Incremental |

**CRÍTICO**: `coletarFormAdmin()` antes hardcodava `diasIncremental: []`, propagando array vazio para todos
os clientes via ConfigSync. Corrigido em 2026-08-17 (commit `400d5f1`) — agora lê os botões selecionados.

### Classes CSS do `#adminMsg`
| Classe | Cor | Uso |
|---|---|---|
| `admin-msg ok` | Verde | Salvamento bem-sucedido |
| `admin-msg err` | Vermelho | Erro crítico — bloqueia ação |
| `admin-msg info` | Azul | Informativo (ex: pré-preenchido do log) |
| `admin-msg warn` | Âmbar | Aviso de agendamento (mesmo dia, horas diferentes) |

### Fonte de dados dos dropdowns
- **Lista de bancos no form admin**: usa `todosHistorico` (não `todosResumo`) para mostrar TODOS os bancos de clientes com múltiplos bancos.

---

## 13. Trava de Conflitos de Agendamento (validarConflitosConfig)

Implementada em `index.html`, chamada por `salvarConfigAdmin()` antes de qualquer PUT.

| Comparação | Condição | Resultado |
|---|---|---|
| FULL × DBCC | mesmo dia **e** mesma hora | 🚫 Crítico — bloqueia save |
| FULL × DBCC | mesmo dia, horas diferentes | ⚠️ Aviso âmbar — salva mesmo assim |
| FULL × Índices | mesmo dia **e** mesma hora | 🚫 Crítico — bloqueia save |
| FULL × Índices | mesmo dia, horas diferentes | ⚠️ Aviso âmbar — salva mesmo assim |
| DBCC × Índices | mesmo dia **e** mesma hora | 🚫 Crítico — bloqueia save |
| DBCC × Índices | mesmo dia, horas diferentes | ⚠️ Aviso âmbar — salva mesmo assim |

Se houver crítico + aviso simultaneamente, o aviso aparece como `<small>` dentro da mensagem vermelha.

---

## 14. Edge Cases Importantes

| Situação | Comportamento |
|---|---|
| Motor rodando em 2 instâncias | Mutex impede — 2ª instância encerra imediatamente |
| FULL no dia certo mas antes da HoraFull | Aguarda (bootstrap guard) |
| Disco cheio | TRAVA-3 aborta antes de tentar qualquer operação |
| FULL externo via SSMS | Detectado por LSN/data → quebra de ciclo → ZIP com sufixo "quebra_" |
| Monitor offline | ConfigSync falha silenciosamente → usa config local |
| RESTORE VERIFYONLY falha | Exceção propagada → backup marcado como Erro |
| Servidor sem login (headless) | Usar SqlBackupWorker.exe como Serviço Windows |
| DiasFull alterado + FULL recente no msdb | `[Segurança]` gera diferencial transitório imediato (sem esperar próximo dia) |
| DiasFull alterado + FULL antigo (> MaxDiasBusca) | `[Segurança]` gera FULL de segurança imediato — reinicia ciclo |
| PastaBase mudou (nova pasta vazia) + sem FULL no msdb | Bootstrap → FULL imediato |
| Arquivo .bak copiado manualmente (sem registro msdb) | `[Segurança]` gera FULL de segurança — não tenta diferencial sem base válida |
| FULL de segurança com incrementais stale na pasta | `LimparBaksDaCiclo()` remove todos os *.bak antes do FULL — evita p03 espúrio |
| Servidor com sessão ativa | Usar SqlBackupTray.exe |
| Config remota aplicada pelo ConfigSync | Persiste automaticamente em appsettings.json (visível no SqlBackupConfig.exe e sobrevive a restarts) |
| Config salva no monitor com conflito de horário | `validarConflitosConfig()` bloqueia (crítico) ou alerta âmbar (aviso) antes do PUT |
| Incremental executado fora do slot | Próxima execução recalculada para o próximo slot alinhado (HoraFull + N×interval) — não acumula drift |
| Task Scheduler com hora de início errada (pré-alinhamento) | `IntervalCorreto()` detecta via "Hora de Início" / "Start Time" e recria a tarefa automaticamente |
| Todos os dias de FULL aparecem marcados no Config | Bug Newtonsoft: usar `ObjectCreationHandling.Replace` em `ConfigService.Carregar()` — já corrigido |
| DiasIncremental zerado em todos os clientes | Bug: `coletarFormAdmin()` hardcodava `diasIncremental: []` — corrigido em 2026-08-17 (monitor) |
| Primeira instalação: campos Telegram/Monitor vazios | TabMonitor pré-preenche padrões (token, chatId, URL, apiKey) — editáveis antes de salvar |

---

## 15. Pontos de Atenção para Futuras Alterações

- **BackupConfig.cs**: ao adicionar campo novo, verificar se precisa ser sincronizado via ConfigSync (lista em `AplicarRemoto` + `PersistirNoJson`) E se precisa ser adicionado ao BackupLog para o monitor.
- **BackupLog.cs**: ao adicionar campo, sempre adicionar a migration correspondente em `Program.cs` (monitor) com `ADD COLUMN IF NOT EXISTS` e atualizar o INSERT.
- **TelegramClient.cs**: ao adicionar campo no BackupLog, adicionar o campo no JSON do `EnviarMonitorAsync`.
- **index.html**: ao adicionar campo no BackupLog, mapear no `nr()` e exibir no card body. Ao adicionar campo no form admin, atualizar `preencherFormAdmin`, `coletarFormAdmin` e `validarConflitosConfig` se for campo de agendamento.
- **Deploy do monitor**: SEMPRE copiar `index.html` e/ou `Program.cs` da solução para o clone git antes de commitar. Os dois diretórios são independentes.
- O arquivo `SqlHelper.cs` tem um método comentado de `BackupLog()` separado — não remover, é referência.
- **`publicar.bat`**: pode falhar no PowerShell por chars Unicode nos comentários. Alternativa: `dotnet publish SqlBackup\SqlBackup.csproj -c Release -r win-x86 --self-contained false -o dist\motor\`.
- **ConfigService.Carregar()**: SEMPRE usar `ObjectCreationHandling.Replace` ao desserializar. Sem isso, listas com default no construtor acumulam itens do JSON por cima dos defaults.
- **Form admin `index.html`**: ao adicionar novo grupo de botões de dias, passar o `containerId` para `getDiasSelecionados(id)` e `setDiasSelecionados(dias, id)`. Lembrar de atualizar `preencherFormAdmin`, `coletarFormAdmin` e `configDoUltimoLog`.
- **TabMonitor.cs**: ao alterar os valores de pre-fill padrão (token, URL, apiKey), lembrar que eles só aparecem quando os campos estão vazios no JSON — clientes já configurados não são afetados.
- **Render cold start**: o Render free-tier hiberna após ~15 min de inatividade e leva ~60s para acordar. Não é bug — é comportamento normal do plano gratuito.
