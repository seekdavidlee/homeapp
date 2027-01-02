ALTER TABLE HomeEnergyPreferences DROP COLUMN Revision;
DELETE FROM SchemaMigrations WHERE Version = '20270102163000';
