ALTER TABLE WeatherPreferences ADD COLUMN AdditionalForecastHours INTEGER NOT NULL DEFAULT 5
    CHECK (AdditionalForecastHours BETWEEN 1 AND 23);
ALTER TABLE WeatherPreferences ADD COLUMN ForecastRotationSeconds INTEGER NOT NULL DEFAULT 15
    CHECK (ForecastRotationSeconds BETWEEN 15 AND 30);
