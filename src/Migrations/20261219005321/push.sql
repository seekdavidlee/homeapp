ALTER TABLE Devices ADD COLUMN DefaultStreamToken TEXT
    CHECK (DefaultStreamToken IS NULL OR (Protocol = 'ONVIF' AND DefaultStreamToken <> ''));
