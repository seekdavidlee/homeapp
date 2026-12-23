-- Older development databases may still have the unused estimate settings table.
DROP TABLE IF EXISTS HvacEnergySettings;
DROP TABLE HvacReadings;
DROP TABLE HvacThermostats;
DROP TABLE DashboardCalendarPrivacy;
DELETE FROM SchemaMigrations WHERE Version = '20261223150345';
