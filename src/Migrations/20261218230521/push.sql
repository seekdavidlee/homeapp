ALTER TABLE RecordingActions ADD COLUMN Sound TEXT
    CHECK (Sound IS NULL OR Sound IN ('classic', 'doorbell'));
ALTER TABLE RecordingActions ADD COLUMN Volume INTEGER NOT NULL DEFAULT 80
    CHECK (typeof(Volume) = 'integer' AND Volume BETWEEN 1 AND 100);
