DELETE FROM DeviceRecordingActions WHERE ActionId IN (SELECT Id FROM RecordingActions WHERE Sound IS NOT NULL);
DELETE FROM RecordingActions WHERE Sound IS NOT NULL;
ALTER TABLE RecordingActions DROP COLUMN Volume;
ALTER TABLE RecordingActions DROP COLUMN Sound;
DELETE FROM SchemaMigrations WHERE Version = '20261218230521';
