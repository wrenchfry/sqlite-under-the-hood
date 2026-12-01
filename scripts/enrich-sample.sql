CREATE INDEX IF NOT EXISTS inventory_category ON inventory(category);
CREATE INDEX IF NOT EXISTS inventory_name ON inventory(name);
-- Leave reusable pages so the bundled example also demonstrates the freelist.
CREATE TABLE sample_discarded(payload BLOB);
INSERT INTO sample_discarded VALUES(zeroblob(16000));
DROP TABLE sample_discarded;
