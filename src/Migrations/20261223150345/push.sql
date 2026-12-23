CREATE TABLE DashboardCalendarPrivacy (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    StartsUtcTicks INTEGER NOT NULL CHECK (StartsUtcTicks >= 0),
    EndsUtcTicks INTEGER NOT NULL CHECK (EndsUtcTicks > StartsUtcTicks AND EndsUtcTicks <= 3155378975999999999)
) STRICT;

CREATE TABLE HvacThermostats (
    Id INTEGER PRIMARY KEY,
    Name TEXT NOT NULL
);

CREATE TABLE HvacReadings (
    ThermostatId INTEGER NOT NULL REFERENCES HvacThermostats(Id),
    Observed INTEGER NOT NULL,
    IndoorTemperature REAL NOT NULL,
    IndoorUnit TEXT NOT NULL CHECK (IndoorUnit IN ('F', 'C')),
    Humidity REAL,
    Mode INTEGER,
    Activity INTEGER,
    OutdoorCelsius REAL,
    RuntimeStart INTEGER,
    RuntimeActivity INTEGER,
    CHECK ((RuntimeStart IS NULL AND RuntimeActivity IS NULL) OR
           (RuntimeStart IS NOT NULL AND RuntimeActivity IS NOT NULL AND RuntimeStart < Observed)),
    PRIMARY KEY (ThermostatId, Observed)
) WITHOUT ROWID;

CREATE INDEX HvacReadingsByTime ON HvacReadings(Observed);
