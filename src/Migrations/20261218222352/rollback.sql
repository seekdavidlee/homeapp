CREATE TABLE PreviousDeviceRecordingActions (
    DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE,
    ActionId TEXT NOT NULL REFERENCES RecordingActions(Id) ON DELETE CASCADE,
    Topic TEXT,
    PRIMARY KEY (DeviceId, ActionId)
);
INSERT INTO PreviousDeviceRecordingActions (DeviceId, ActionId, Topic)
SELECT DeviceId, ActionId, Topic FROM DeviceRecordingActions;
DROP TABLE DeviceRecordingActions;
ALTER TABLE PreviousDeviceRecordingActions RENAME TO DeviceRecordingActions;
DELETE FROM SchemaMigrations WHERE Version = '20261218222352';
