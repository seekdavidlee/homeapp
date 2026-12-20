CREATE TABLE DeviceIdSequence (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    LastId INTEGER NOT NULL CHECK (typeof(LastId) = 'integer' AND LastId >= 0)
);

INSERT INTO DeviceIdSequence (Singleton, LastId)
SELECT 1, MAX(0, COALESCE(MAX(Id), 0)) FROM Devices;

CREATE TABLE DashboardSettings (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    MainDeviceId INTEGER REFERENCES Devices(Id) ON DELETE SET NULL,
    RotationSeconds INTEGER NOT NULL CHECK (typeof(RotationSeconds) = 'integer' AND RotationSeconds BETWEEN 10 AND 60)
);
INSERT INTO DashboardSettings (Singleton, RotationSeconds) VALUES (1, 30);
