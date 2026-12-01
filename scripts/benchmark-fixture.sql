PRAGMA page_size = 4096;
CREATE TABLE measurements (id INTEGER PRIMARY KEY, label TEXT, reading REAL);
CREATE INDEX measurements_label ON measurements(label);
WITH RECURSIVE sequence(value) AS (
    VALUES(1) UNION ALL SELECT value + 1 FROM sequence WHERE value < 100000
)
INSERT INTO measurements
SELECT value, printf('sensor-%06d', value), value * 0.25 FROM sequence;
ANALYZE;
