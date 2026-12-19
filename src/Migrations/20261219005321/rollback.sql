DROP TABLE DeviceEventTopics;
DROP TABLE DeviceRecordingActions;
DROP TABLE RecordingActions;
DROP TABLE DeviceLogs;
DROP TABLE Devices;
DELETE FROM SchemaMigrations WHERE Version = '20261219005321';
