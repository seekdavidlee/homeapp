CREATE TABLE DeviceIdSequence (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    LastId INTEGER NOT NULL CHECK (typeof(LastId) = 'integer' AND LastId >= 0)
);

INSERT INTO DeviceIdSequence (Singleton, LastId)
SELECT 1, MAX(0, COALESCE(MAX(Id), 0)) FROM Devices;
