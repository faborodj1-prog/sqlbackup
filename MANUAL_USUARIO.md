# SqlBackup — Manual do Usuário

> Versão .NET 8 | SQL Server 2012 ou superior | Windows 7/10/11/Server

---

## O que é o SqlBackup?

O SqlBackup é um sistema automático de backup para bancos de dados SQL Server. Ele gera backups periodicamente, verifica a integridade de cada arquivo gerado, envia notificações pelo Telegram e publica o status em um painel web acessível de qualquer lugar.

Ele substitui backups manuais ou scripts `.bat` por uma solução gerenciada, com controle de ciclo, detecção de problemas e histórico centralizado.

---

## Componentes instalados no servidor

| Arquivo | Função |
|---|---|
| `SqlBackup.exe` | Motor — realiza o backup de fato |
| `SqlBackupConfig.exe` | Painel de configuração (interface gráfica) |
| `SqlBackupTray.exe` | Inicia automaticamente com o Windows (servidor com login) |
| `SqlBackupWorker.exe` | Serviço Windows — para servidores sem login permanente |
| `appsettings.json` | Arquivo de configuração (editado pelo SqlBackupConfig) |

---

## Instalação

1. Copie a pasta `dist\deploy\` para `C:\Infototal\SqlBackup\` no servidor
2. Execute `SqlBackupConfig.exe` **como Administrador**
3. Configure cada aba conforme explicado abaixo
4. Escolha o modo de execução (Tray ou Serviço) na aba Agendamento
5. Clique em **Salvar**

---

## Aba: Conexão

Configura como o SqlBackup se conecta ao SQL Server.

| Campo | Descrição | Exemplo |
|---|---|---|
| **Instância** | Nome do servidor\instância SQL | `localhost\sqlexpress` |
| **Porta** | Porta TCP (deixar 1433 para padrão) | `1433` |
| **Banco** | Nome do banco de dados a ser protegido | `food` |
| **Usuário** | Login SQL Server com permissão de backup | `sa` |
| **Senha** | Senha do usuário acima | `****` |

> 💡 O usuário precisa da permissão `db_backupoperator` no banco e `VIEW SERVER STATE` no servidor.

Use o botão **Testar Conexão** para verificar antes de salvar.

---

## Aba: Backup

Define onde os arquivos de backup serão armazenados e por quanto tempo.

| Campo | Descrição | Padrão |
|---|---|---|
| **Pasta Base** | Local onde os arquivos `.bak` e ZIPs são gravados | `C:\Infototal\Backup` |
| **Retenção de ZIPs (dias)** | Ciclos compactados mais antigos que isto são apagados | `5` |
| **Busca de ciclo anterior (dias)** | Janela para localizar e compactar o ciclo anterior | `10` |
| **Espaço mínimo (GB)** | Aborta o backup se o disco livre for menor que este valor | `5` |

### Estrutura criada automaticamente

```
C:\Infototal\Backup\
  ciclo_01052026\       ← backup do ciclo iniciado em 01/05
    food_full_01052026.bak
    food_inc_p01.bak
    food_inc_p02.bak
  zip\
    01052026.zip        ← ciclo anterior compactado
  logs\                 ← registros de cada execução
  ultimo_status.json    ← status atual (lido pelo ícone da bandeja)
```

---

## Aba: Agendamento

Define **quando** os backups são executados e **como** o motor é iniciado.

### Backup FULL

| Campo | Descrição | Exemplo |
|---|---|---|
| **Dias do FULL** | Dias da semana em que um backup completo é gerado | `Segunda, Quinta` |
| **Hora do FULL** | Horário em que o FULL é executado | `01:00` |

O FULL reinicia o ciclo de backups. Todos os incrementais entre dois FULLs pertencem ao mesmo ciclo.

### Janela Segura de FULL

| Campo | Descrição |
|---|---|
| **Janela — Início** | Início do período em que FULLs de emergência são permitidos |
| **Janela — Fim** | Fim deste período |

> Esta janela protege o servidor de produção: mesmo que o motor precise gerar um FULL fora do ciclo planejado (ex: após detecção de backup externo), ele só o fará dentro desta janela. Fora dela, aguarda.

### Backup Incremental

| Campo | Descrição | Padrão |
|---|---|---|
| **Intervalo (horas)** | Com que frequência o motor roda entre os FULLs | `2` |

Em bancos com Recovery Model **SIMPLE** → gera **diferencial** (captura tudo desde o FULL).
Em bancos com Recovery Model **FULL** → gera **LOG de transação** (captura apenas o delta desde o LOG anterior).

### DBCC CHECKDB (verificação de integridade)

| Campo | Descrição | Padrão |
|---|---|---|
| **Dia** | Dia da semana para rodar o DBCC | `Sábado` |
| **Hora** | Horário de início | `23:00` |

O DBCC verifica a integridade física e lógica do banco. Se encontrar corrupção, o motor não prossegue e envia alerta.

### Reorganização de Índices

| Campo | Descrição | Padrão |
|---|---|---|
| **Dia** | Dia da semana para reorganizar índices | `Domingo` |
| **Hora** | Horário de início | `02:00` |

Índices fragmentados acima de 20% são **reorganizados**; acima de 40% são **reconstruídos**.

### Modo de Execução

| Modo | Quando usar |
|---|---|
| **Tray (ícone na bandeja)** | Servidor onde um usuário fica logado. O ícone aparece na bandeja mostrando status. |
| **Serviço Windows** | Servidor sem login permanente (headless). Roda em segundo plano, inicia com o Windows, independente de login. |

**Para instalar como Serviço Windows**: selecione "Serviço Windows" e clique em **Instalar Serviço**. O sistema registra o `SqlBackupWorker.exe` como serviço e o inicia automaticamente.

---

## Aba: Telegram

Permite receber notificações de cada backup diretamente no Telegram.

| Campo | Descrição |
|---|---|
| **Ativar Telegram** | Liga/desliga notificações |
| **Token do Bot** | Obtido no BotFather do Telegram (`/newbot`) |
| **Chat ID** | ID do chat ou grupo que receberá as mensagens |

### O que é notificado

Após cada execução, o motor envia uma mensagem contendo:
- ✅ OK / 🚨 Erro / ⚠️ Alerta
- Nome do banco, tipo de backup (FULL / Diferencial / LOG)
- Tamanho do banco (dados + log em GB)
- Espaço livre no disco de backup
- Configuração de agendamento ativa

### Aba: Monitor Remoto

Permite conectar o SqlBackup ao painel web centralizado.

| Campo | Descrição |
|---|---|
| **Ativar Monitor** | Liga/desliga envio de dados ao painel web |
| **URL do Monitor** | Endereço do painel (ex: `https://seu-app.onrender.com`) |
| **API Key** | Chave de acesso (fornecida pelo administrador do painel) |

---

## Painel Web (Monitor)

Acesse o painel em qualquer navegador para ver o status de todos os bancos monitorados.

### Cards de Status

Cada banco aparece como um card colorido:
- 🟢 **Verde** — backup OK
- 🟠 **Laranja** — alerta (ciclo atrasado, disco baixo, etc.)
- 🔴 **Vermelho** — erro crítico

Clique em um card para **expandir** e ver:
- Tamanho do banco (dados + log)
- Servidor e edição do SQL Server
- Configuração de agendamento (FULL, incremental, DBCC, índices)
- Espaço livre no disco de backup
- Próxima execução programada

### Configuração Remota (botão ⚙ Config)

Permite alterar horários e thresholds de qualquer banco **sem acessar o servidor físico**.

1. Clique em **⚙ Config** no canto superior direito
2. Digite a senha de administrador
3. Selecione o banco desejado
4. Ajuste as configurações nas abas disponíveis
5. Clique em **Salvar config remota**

Na próxima execução do motor, a configuração remota é aplicada automaticamente (sobrescreve os campos correspondentes do `appsettings.json` em memória — o arquivo local não é modificado).

> **Segurança**: senhas, tokens e chaves de API **nunca** são enviados ao painel. Apenas agendamentos e thresholds são sincronizados.

### Histórico de Eventos

A tabela inferior mostra todos os backups registrados, com filtros por tipo (OK/Erro/Alerta), banco, estratégia e período.

### Gráfico de Tamanho

Exibe a evolução do tamanho do banco ao longo do tempo. Útil para detectar crescimento anormal.

---

## Thresholds — O que Fazem

### Threshold de FULL+LOG por Tamanho

Se o banco ultrapassar este tamanho em GB, o motor envia um **alerta** sugerindo migrar para Recovery Model FULL. O motor **não faz a migração automaticamente** — o administrador decide.

Para migrar manualmente:
```sql
ALTER DATABASE [nome_do_banco] SET RECOVERY FULL
```

### Threshold de FULL+LOG por Escrita

Mesma lógica, mas baseado no percentual de páginas modificadas desde o último FULL.
Detecta bancos pequenos mas com alto volume de escrita.

### Shrink do Log

Se o arquivo de log (`.ldf`) for maior que N% do tamanho dos dados, o motor executa um `SHRINKFILE` automaticamente após o FULL. Só válido em modo SIMPLE — sem risco à cadeia de LOG.

### Reserva de Memória SQL Server

O SQL Server tem tendência a consumir toda a memória disponível. Este threshold configura o `max server memory` para deixar uma reserva para o Windows.

Exemplo: RAM 16 GB, reserva 50% → `max server memory = 8192 MB`

### Alerta de Espaço Livre

Quando o disco da pasta de backup cair abaixo deste valor (GB), o motor envia alerta.

### Espaço Mínimo para Backup

Valor de segurança: se o disco tiver menos que este espaço, o backup é abortado antes de começar. Evita corrupção por disco cheio durante a gravação.

---

## Ciclo de Backup — Como Funciona

O SqlBackup usa o conceito de **ciclo** baseado no FULL:

```
Segunda 01:00  → FULL (inicia ciclo_01052026)
Segunda 03:00  → Diferencial p01
Segunda 05:00  → Diferencial p02
Terça   01:00  → Diferencial p03
...
Quinta  00:59  → Diferencial p09  (último antes do próximo FULL)
Quinta  01:00  → FULL (fecha ciclo_01052026 → zip, inicia ciclo_04052026)
```

Ao fechar um ciclo, o motor:
1. Gera um **diferencial final** do ciclo antigo
2. Compacta tudo em `zip\01052026.zip`
3. Apaga a pasta antiga
4. Inicia o novo ciclo com o FULL recém-gerado

---

## Verificação de Integridade (RESTORE VERIFYONLY)

Após **cada** arquivo de backup gerado (FULL, diferencial ou LOG), o motor executa automaticamente:

```sql
RESTORE VERIFYONLY FROM DISK='arquivo.bak' WITH CHECKSUM
```

Este comando verifica se o arquivo pode ser restaurado sem realmente restaurá-lo. Se o arquivo estiver corrompido, a execução é marcada como **Erro** e uma notificação é enviada imediatamente.

---

## Logs

Os logs ficam em `PastaBase\logs\` organizados por data:

```
C:\Infototal\Backup\logs\
  sqlbackup_2026-05-21.log
  sqlbackup_2026-05-20.log
  ...
```

Cada linha registra: timestamp, nível (INFO/WARN/ERROR/OK) e mensagem.
Em caso de problema, os logs são a primeira fonte de diagnóstico.

---

## Resolução de Problemas

| Sintoma | Possível causa | Solução |
|---|---|---|
| Backup não executou | Serviço/Tray não está rodando | Verifique no Gerenciador de Tarefas ou Serviços do Windows |
| "Espaço insuficiente" | Disco de backup cheio | Libere espaço ou reduza MaxDiasZip |
| "Outra instância rodando" | Mutex ativo — backup anterior não terminou | Aguarde ou finalize o processo `SqlBackup.exe` |
| "FULL bloqueado — fora da janela" | Execução fora da JanelaFull | Ajuste JanelaFullInicio/Fim ou aguarde a próxima janela |
| "LSN inválido" | Backup externo alterou a cadeia de LSN | Normal — o motor detecta e quebra o ciclo automaticamente |
| Card vermelho no painel | Backup com erro | Clique no card para ver o detalhe e consulte os logs locais |
| Config remota não aplicada | MonitorAtivo = false ou motor offline | Verifique conexão e configuração da aba Monitor |

---

## Boas Práticas

1. **Pasta de backup em disco separado** do banco de dados — falha no disco de dados não afeta o backup
2. **Manter pelo menos 5 dias de ZIPs** (`MaxDiasZip = 5`) para ter margem de recuperação
3. **Monitorar o painel regularmente** — cards laranjas/vermelhos precisam de atenção
4. **Testar restore periodicamente** — o VERIFYONLY garante que o arquivo é válido, mas um restore real em ambiente de teste confirma o processo completo
5. **Nunca apagar manualmente** os arquivos `.bak` da pasta do ciclo ativo — isso quebra a cadeia de incrementais
