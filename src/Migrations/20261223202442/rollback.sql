DELETE FROM DeviceRecordingActions WHERE ActionId IN (SELECT Id FROM RecordingActions WHERE DetectPerson=1);
ALTER TABLE RecordingActions DROP COLUMN DetectPerson;
ALTER TABLE Devices DROP COLUMN PersonConfidence;
DROP TABLE VisionSettings;
DELETE FROM SchemaMigrations WHERE Version = '20261223202442';
