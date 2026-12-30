CREATE TABLE HomeMaintenancePreferences (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    BaseUrl TEXT,
    ProtectedKey TEXT CHECK (ProtectedKey IS NULL OR BaseUrl IS NOT NULL),
    PollMinutes INTEGER NOT NULL CHECK (PollMinutes BETWEEN 1 AND 120)
) STRICT;
