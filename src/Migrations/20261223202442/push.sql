CREATE TABLE VisionSettings (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    Url TEXT NOT NULL,
    ProtectedToken TEXT NOT NULL
) STRICT;

ALTER TABLE Devices ADD COLUMN PersonConfidence INTEGER NOT NULL DEFAULT 60
    CHECK (typeof(PersonConfidence) = 'integer' AND PersonConfidence BETWEEN 10 AND 100);
ALTER TABLE RecordingActions ADD COLUMN DetectPerson INTEGER NOT NULL DEFAULT 0 CHECK (DetectPerson IN (0, 1));
