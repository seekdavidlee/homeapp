CREATE TABLE RecordingActions (
    Id TEXT PRIMARY KEY NOT NULL,
    Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 100),
    ProtectedSas TEXT NOT NULL,
    Prefix TEXT NOT NULL,
    Topic TEXT
);

CREATE TABLE DeviceRecordingActions (
    DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE,
    ActionId TEXT NOT NULL REFERENCES RecordingActions(Id) ON DELETE CASCADE,
    PRIMARY KEY (DeviceId, ActionId)
);
