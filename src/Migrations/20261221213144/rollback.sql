DELETE FROM RecordingActions WHERE DashboardSeconds IS NOT NULL;
ALTER TABLE RecordingActions DROP COLUMN DashboardSeconds;
DROP TABLE TccAccount;
DELETE FROM SchemaMigrations WHERE Version = '20261221213144';
