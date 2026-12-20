CREATE TABLE WeatherPreferences (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    Enabled INTEGER NOT NULL CHECK (Enabled IN (0, 1)),
    Zip TEXT NOT NULL CHECK (Zip GLOB '[0-9][0-9][0-9][0-9][0-9]'),
    City TEXT NOT NULL,
    State TEXT NOT NULL,
    Latitude REAL NOT NULL CHECK (Latitude BETWEEN -90 AND 90),
    Longitude REAL NOT NULL CHECK (Longitude BETWEEN -180 AND 180),
    TimeZone TEXT NOT NULL,
    OverrideLatitude REAL CHECK (OverrideLatitude BETWEEN -90 AND 90),
    OverrideLongitude REAL CHECK (OverrideLongitude BETWEEN -180 AND 180),
    Celsius INTEGER NOT NULL CHECK (Celsius IN (0, 1)),
    KilometersPerHour INTEGER NOT NULL CHECK (KilometersPerHour IN (0, 1)),
    ForecastDays INTEGER NOT NULL CHECK (ForecastDays IN (1, 2, 7)),
    ShowAlerts INTEGER NOT NULL CHECK (ShowAlerts IN (0, 1)),
    CHECK ((OverrideLatitude IS NULL) = (OverrideLongitude IS NULL))
);
