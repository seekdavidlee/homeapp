ALTER TABLE DeviceRecordingActions DROP COLUMN DurationSeconds;
DELETE FROM SchemaMigrations WHERE Version = '20261218232549';
