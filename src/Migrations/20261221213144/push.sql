CREATE TABLE TccAccount (
    Singleton INTEGER PRIMARY KEY CHECK (Singleton = 1),
    ProtectedUsername TEXT NOT NULL,
    ProtectedPassword TEXT NOT NULL
);
