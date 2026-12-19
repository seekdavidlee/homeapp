ALTER TABLE Devices DROP COLUMN DefaultStreamToken;
DELETE FROM SchemaMigrations WHERE Version = '20261219005321';
