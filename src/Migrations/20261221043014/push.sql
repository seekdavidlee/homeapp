CREATE TABLE DashboardReminders (
    Id TEXT PRIMARY KEY NOT NULL,
    Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 100),
    Weekday INTEGER NOT NULL CHECK (Weekday BETWEEN 0 AND 6),
    MonthOrdinal INTEGER CHECK (MonthOrdinal IS NULL OR MonthOrdinal BETWEEN 1 AND 5)
);

CREATE TABLE DashboardCalendarPreferences (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    Enabled INTEGER NOT NULL CHECK (Enabled IN (0, 1)),
    ProtectedFeed TEXT
);

INSERT INTO DashboardCalendarPreferences (Singleton, Enabled) VALUES (1, 0);
