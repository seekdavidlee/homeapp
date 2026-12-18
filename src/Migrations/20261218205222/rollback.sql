CREATE TEMP TABLE CompatibleActionTriggers (Compatible INTEGER CHECK (Compatible = 1));
INSERT INTO CompatibleActionTriggers
SELECT NOT EXISTS (
    SELECT 1 FROM DeviceRecordingActions a
    JOIN DeviceRecordingActions b ON a.ActionId = b.ActionId AND a.Topic IS NOT b.Topic
);
DROP TABLE CompatibleActionTriggers;

ALTER TABLE RecordingActions ADD COLUMN Topic TEXT;
UPDATE RecordingActions
SET Topic = (SELECT Topic FROM DeviceRecordingActions WHERE ActionId = Id LIMIT 1);
ALTER TABLE DeviceRecordingActions DROP COLUMN Topic;
DROP TABLE DeviceEventTopics;
DELETE FROM SchemaMigrations WHERE Version = '20261218205222';
