CREATE TABLE DashboardSettings (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    MainDeviceId INTEGER REFERENCES Devices(Id) ON DELETE SET NULL,
    RotationSeconds INTEGER NOT NULL CHECK (typeof(RotationSeconds) = 'integer' AND RotationSeconds BETWEEN 10 AND 60)
);
INSERT INTO DashboardSettings (Singleton, RotationSeconds) VALUES (1, 30);
