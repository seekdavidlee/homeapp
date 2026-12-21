CREATE TABLE DashboardReminders (
    Id TEXT PRIMARY KEY NOT NULL,
    Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 100),
    Weekday INTEGER NOT NULL CHECK (Weekday BETWEEN 0 AND 6),
    MonthOrdinal INTEGER CHECK (MonthOrdinal IS NULL OR MonthOrdinal BETWEEN 1 AND 5)
);
