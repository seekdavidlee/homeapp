CREATE TABLE TccAccount (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    ProtectedUsername TEXT NOT NULL,
    ProtectedPassword TEXT NOT NULL
);

ALTER TABLE RecordingActions ADD COLUMN DashboardSeconds INTEGER
    CHECK (DashboardSeconds IS NULL OR (typeof(DashboardSeconds) = 'integer' AND DashboardSeconds BETWEEN 5 AND 60 AND Sound IS NULL));
