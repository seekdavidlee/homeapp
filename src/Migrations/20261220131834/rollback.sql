ALTER TABLE WeatherPreferences DROP COLUMN ForecastRotationSeconds;
ALTER TABLE WeatherPreferences DROP COLUMN AdditionalForecastHours;
DELETE FROM SchemaMigrations WHERE Version='20261220131834';
