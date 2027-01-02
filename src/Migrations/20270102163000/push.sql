ALTER TABLE HomeEnergyPreferences ADD COLUMN Revision TEXT NOT NULL DEFAULT '';
UPDATE HomeEnergyPreferences SET Revision = lower(hex(randomblob(16)));
