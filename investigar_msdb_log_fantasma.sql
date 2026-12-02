-- ============================================================
-- Investigação: registro "fantasma" de LOG no msdb
-- Arquivo suspeito: food_log_p100_070626_1016.bak
-- Banco: food
-- Saída formatada para arquivo de texto (sqlcmd -o ...)
-- ============================================================
SET NOCOUNT ON;
USE msdb;

PRINT '==================================================================';
PRINT '1) TODO O HISTORICO DE BACKUPS DO BANCO "food" (mais recente primeiro)';
PRINT '==================================================================';
SELECT
    bs.backup_set_id,
    bs.database_name,
    bs.backup_start_date,
    bs.backup_finish_date,
    bs.type                         AS tipo,            -- D=Full, I=Diferencial, L=Log
    bs.first_lsn,
    bs.last_lsn,
    bs.checkpoint_lsn,
    bs.database_backup_lsn,
    bs.is_copy_only,
    bs.user_name                    AS usuario,
    bs.machine_name                 AS maquina,
    bs.server_name                  AS servidor,
    bmf.physical_device_name        AS caminho_fisico,
    bmf.logical_device_name
FROM msdb.dbo.backupset bs
JOIN msdb.dbo.backupmediafamily bmf
    ON bs.media_set_id = bmf.media_set_id
WHERE bs.database_name = 'food'
ORDER BY bs.backup_start_date DESC;

PRINT '';
PRINT '==================================================================';
PRINT '2) BACKUPS DE LOG (tipo L) DOS ULTIMOS 3 DIAS';
PRINT '==================================================================';
SELECT
    bs.backup_set_id,
    bs.backup_start_date,
    bs.backup_finish_date,
    bs.type                         AS tipo,
    bs.first_lsn,
    bs.last_lsn,
    bs.user_name                    AS usuario,
    bs.machine_name                 AS maquina,
    bmf.physical_device_name        AS caminho_fisico
FROM msdb.dbo.backupset bs
JOIN msdb.dbo.backupmediafamily bmf
    ON bs.media_set_id = bmf.media_set_id
WHERE bs.database_name = 'food'
  AND bs.type = 'L'
  AND bs.backup_start_date >= DATEADD(DAY, -3, GETDATE())
ORDER BY bs.backup_start_date DESC;

PRINT '';
PRINT '==================================================================';
PRINT '3) BUSCA PELO LSN "FANTASMA" REPORTADO PELO MOTOR (last_lsn = 35860000003938300001)';
PRINT '==================================================================';
SELECT
    bs.backup_set_id,
    bs.backup_start_date,
    bs.backup_finish_date,
    bs.type                         AS tipo,
    bs.first_lsn,
    bs.last_lsn,
    bs.user_name                    AS usuario,
    bs.machine_name                 AS maquina,
    bmf.physical_device_name        AS caminho_fisico
FROM msdb.dbo.backupset bs
JOIN msdb.dbo.backupmediafamily bmf
    ON bs.media_set_id = bmf.media_set_id
WHERE bs.database_name = 'food'
  AND bs.last_lsn = 35860000003938300001;

PRINT '';
PRINT '==================================================================';
PRINT '4) BUSCA POR NOME DE ARQUIVO CONTENDO "p100" OU "1016" NO CAMINHO FISICO';
PRINT '==================================================================';
SELECT
    bs.backup_set_id,
    bs.backup_start_date,
    bs.type                         AS tipo,
    bs.user_name                    AS usuario,
    bs.machine_name                 AS maquina,
    bmf.physical_device_name        AS caminho_fisico
FROM msdb.dbo.backupset bs
JOIN msdb.dbo.backupmediafamily bmf
    ON bs.media_set_id = bmf.media_set_id
WHERE bmf.physical_device_name LIKE '%p100%'
   OR bmf.physical_device_name LIKE '%1016%';

PRINT '';
PRINT '==================================================================';
PRINT 'FIM DA INVESTIGACAO';
PRINT '==================================================================';
