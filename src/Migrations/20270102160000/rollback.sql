DROP TABLE HomeEnergyPreferences;
CREATE TABLE TccAccount (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    ProtectedUsername TEXT NOT NULL,
    ProtectedPassword TEXT NOT NULL
);
DELETE FROM SchemaMigrations WHERE Version = '20270102160000';
