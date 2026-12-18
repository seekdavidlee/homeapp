CREATE TABLE Devices (
    Id INTEGER PRIMARY KEY,
    DisplayName TEXT NOT NULL CHECK (length(trim(DisplayName)) BETWEEN 1 AND 100),
    Protocol TEXT NOT NULL CHECK (Protocol IN ('ONVIF', 'RTSP')),
    Endpoint TEXT NOT NULL,
    Username TEXT NOT NULL,
    ProtectedPassword TEXT NOT NULL,
    Revision INTEGER NOT NULL DEFAULT 1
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
