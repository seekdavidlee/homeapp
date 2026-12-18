ALTER TABLE DeviceRecordingActions ADD COLUMN QuietSeconds INTEGER NOT NULL DEFAULT 30
    CHECK (typeof(QuietSeconds) = 'integer' AND QuietSeconds BETWEEN 1 AND 3600);
