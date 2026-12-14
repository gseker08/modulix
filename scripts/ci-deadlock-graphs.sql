-- CI tanisi: SQL Server'in yerlesik system_health olay oturumundan son deadlock grafiklerini (xml_deadlock_report) yazar.
-- Entegrasyon testlerinde ara sira gorulen "deadlock victim" hatasinin kok nedenini bulmak icin (hangi oturumlar, hangi
-- ifadeler, hangi kilitler). sa ile calisir; yalnizca CI'daki gecici SQL Server'da kullanilir (.github/workflows/ci.yml).
--
-- system_health olaylari dosyaya en cok 120 sn gecikmeyle yazar; oturumu durdurup baslatmak bekleyen olaylari hemen yazdirir
-- (testin son iki dakikasindaki deadlock da gorunsun diye).
SET NOCOUNT ON;

ALTER EVENT SESSION [system_health] ON SERVER STATE = STOP;
ALTER EVENT SESSION [system_health] ON SERVER STATE = START;

SELECT COUNT(*) AS deadlock_sayisi
FROM sys.fn_xe_file_target_read_file(N'/var/opt/mssql/log/system_health*.xel', NULL, NULL, NULL)
WHERE object_name = N'xml_deadlock_report';

-- En yeni 20 grafik; her satir tek bir <event> XML'idir (sqlcmd -y 0 ile kesilmeden yazilir).
SELECT TOP (20) CONVERT(nvarchar(max), event_data) AS deadlock_xml
FROM sys.fn_xe_file_target_read_file(N'/var/opt/mssql/log/system_health*.xel', NULL, NULL, NULL)
WHERE object_name = N'xml_deadlock_report'
ORDER BY timestamp_utc DESC;
