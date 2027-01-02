CREATE TABLE HomeEnergyPreferences (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    BaseUrl TEXT,
    ProtectedKey TEXT CHECK (ProtectedKey IS NULL OR BaseUrl IS NOT NULL),
    PollMinutes INTEGER NOT NULL CHECK (PollMinutes BETWEEN 1 AND 120),
    Enabled INTEGER NOT NULL CHECK (Enabled IN (0, 1) AND (Enabled = 0 OR ProtectedKey IS NOT NULL))
) STRICT;

DROP TABLE TccAccount;
