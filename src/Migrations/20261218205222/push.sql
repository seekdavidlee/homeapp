ALTER TABLE DeviceRecordingActions ADD COLUMN Topic TEXT;
UPDATE DeviceRecordingActions
SET Topic = (SELECT Topic FROM RecordingActions WHERE Id = ActionId);
ALTER TABLE RecordingActions DROP COLUMN Topic;

CREATE TABLE DeviceEventTopics (
    DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE,
    Topic TEXT NOT NULL,
    PRIMARY KEY (DeviceId, Topic)
);

-- Older diagnostics stored the topic followed by the operation in the label.
WITH Events AS (
    SELECT DeviceId, Label, instr(Label, ' ') AS Separator
    FROM DeviceLogs WHERE Kind = 'Event'
), Topics AS (
    SELECT DeviceId, CASE WHEN Separator = 0 THEN Label ELSE substr(Label, 1, Separator - 1) END AS Topic
    FROM Events
    WHERE Separator = 0 OR substr(Label, Separator + 1) IN ('Initialized', 'Changed', 'Deleted')
)
INSERT INTO DeviceEventTopics (DeviceId, Topic)
SELECT DISTINCT DeviceId, Topic FROM Topics
WHERE length(Topic) BETWEEN 1 AND 512 AND Topic <> '[redacted]' AND instr(Topic, '://') = 0
    AND Topic NOT GLOB ('*[' || char(1) || '-' || char(32) || char(127) || ']*');
