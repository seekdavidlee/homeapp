CREATE TABLE RecordingSessions (
    Id TEXT PRIMARY KEY NOT NULL,
    ActionId TEXT NOT NULL,
    Camera TEXT NOT NULL,
    Topic TEXT NOT NULL,
    TriggerTicks INTEGER NOT NULL,
    ThumbnailContainer TEXT,
    ThumbnailBlobName TEXT
);
CREATE INDEX RecordingSessionsRecent ON RecordingSessions (TriggerTicks DESC, Id DESC);
CREATE INDEX RecordingSessionsByAction ON RecordingSessions (ActionId, TriggerTicks DESC, Id DESC);

CREATE TABLE RecordingParts (
    SessionId TEXT NOT NULL REFERENCES RecordingSessions(Id) ON DELETE CASCADE,
    Number INTEGER NOT NULL,
    FileName TEXT NOT NULL UNIQUE,
    Unavailable INTEGER NOT NULL DEFAULT 0,
    Container TEXT,
    BlobName TEXT,
    PRIMARY KEY (SessionId, Number)
);
