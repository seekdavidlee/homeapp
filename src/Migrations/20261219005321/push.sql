CREATE TABLE Devices (
    Id INTEGER PRIMARY KEY,
    DisplayName TEXT NOT NULL CHECK (length(trim(DisplayName)) BETWEEN 1 AND 100),
    Protocol TEXT NOT NULL CHECK (Protocol IN ('ONVIF', 'RTSP')),
    Endpoint TEXT NOT NULL,
    Username TEXT NOT NULL,
    ProtectedPassword TEXT NOT NULL,
    Revision INTEGER NOT NULL DEFAULT 1,
    DefaultStreamToken TEXT
        CHECK (DefaultStreamToken IS NULL OR (Protocol = 'ONVIF' AND DefaultStreamToken <> ''))
);

CREATE TABLE DeviceLogs (
    Id INTEGER PRIMARY KEY,
    DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE,
    Kind TEXT NOT NULL CHECK (Kind IN ('Connection', 'Motion', 'Event')),
    Received INTEGER NOT NULL,
    Label TEXT NOT NULL,
    Details TEXT NOT NULL
);
CREATE INDEX DeviceLogsRecent ON DeviceLogs(DeviceId, Kind, Id DESC);

CREATE TABLE RecordingActions (
    Id TEXT PRIMARY KEY NOT NULL,
    Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 100),
    ProtectedSas TEXT NOT NULL,
    Prefix TEXT NOT NULL,
    Sound TEXT CHECK (Sound IS NULL OR Sound IN ('classic', 'doorbell')),
    Volume INTEGER NOT NULL DEFAULT 80
        CHECK (typeof(Volume) = 'integer' AND Volume BETWEEN 1 AND 100)
);

CREATE TABLE DeviceRecordingActions (
    DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE,
    ActionId TEXT NOT NULL REFERENCES RecordingActions(Id) ON DELETE CASCADE,
    Topic TEXT,
    QuietSeconds INTEGER NOT NULL DEFAULT 30
        CHECK (typeof(QuietSeconds) = 'integer' AND QuietSeconds BETWEEN 1 AND 3600),
    DurationSeconds INTEGER NOT NULL DEFAULT 2
        CHECK (typeof(DurationSeconds) = 'integer' AND DurationSeconds BETWEEN 1 AND 300),
    PRIMARY KEY (DeviceId, ActionId)
);

CREATE TABLE DeviceEventTopics (
    DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE,
    Topic TEXT NOT NULL,
    PRIMARY KEY (DeviceId, Topic)
);
