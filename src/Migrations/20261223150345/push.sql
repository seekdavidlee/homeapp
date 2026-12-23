CREATE TABLE DashboardCalendarPrivacy (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    StartsUtcTicks INTEGER NOT NULL CHECK (StartsUtcTicks >= 0),
    EndsUtcTicks INTEGER NOT NULL CHECK (EndsUtcTicks > StartsUtcTicks AND EndsUtcTicks <= 3155378975999999999)
) STRICT;
