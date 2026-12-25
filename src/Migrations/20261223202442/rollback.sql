DELETE FROM DeviceRecordingActions
WHERE Topic = 'Vision motion'
  AND DeviceId IN (SELECT Id FROM Devices WHERE Protocol = 'RTSP');
ALTER TABLE RecordingActions DROP COLUMN DetectPerson;
ALTER TABLE Devices DROP COLUMN PersonConfidence;
DROP TABLE VisionSettings;
DELETE FROM SchemaMigrations WHERE Version = '20261223202442';
