ALTER TABLE DeviceRecordingActions ADD COLUMN DurationSeconds INTEGER NOT NULL DEFAULT 2
    CHECK (typeof(DurationSeconds) = 'integer' AND DurationSeconds BETWEEN 1 AND 300);
