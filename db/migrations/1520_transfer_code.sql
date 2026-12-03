-- 1520: every stock transfer gets an ID that is unique in the company, ST-<from store code>-<to store code>-<number>, numbered along each route
-- (ST-MAIN-LHR-001). The ID is given when the transfer is created and does not change if a store code changes later. transfer_no stays as it was.
ALTER TABLE inv.transfers ADD COLUMN route_no bigint;
ALTER TABLE inv.transfers ADD COLUMN transfer_code text;

-- the transfers already made are numbered in the order they were created
WITH numbered AS (
    SELECT t.company_id, t.id, fs.code AS from_code, ts.code AS to_code,
           row_number() OVER (PARTITION BY t.company_id, t.from_store_id, t.to_store_id ORDER BY t.created_at, t.transfer_no, t.id) AS n
      FROM inv.transfers t
      JOIN core.stores fs ON fs.company_id = t.company_id AND fs.id = t.from_store_id
      JOIN core.stores ts ON ts.company_id = t.company_id AND ts.id = t.to_store_id
)
UPDATE inv.transfers t
   SET route_no = n.n,
       transfer_code = 'ST-' || upper(n.from_code::text) || '-' || upper(n.to_code::text) || '-' || lpad(n.n::text, greatest(3, length(n.n::text)), '0')
  FROM numbered n
 WHERE t.company_id = n.company_id AND t.id = n.id;

CREATE FUNCTION inv.assign_transfer_code() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    v_from text;
    v_to text;
BEGIN
    -- one transfer at a time along a route, so that two never take the same number
    PERFORM pg_advisory_xact_lock(hashtextextended(NEW.company_id::text || NEW.from_store_id::text || NEW.to_store_id::text, 0));
    SELECT upper(code::text) INTO v_from FROM core.stores WHERE company_id = NEW.company_id AND id = NEW.from_store_id;
    SELECT upper(code::text) INTO v_to FROM core.stores WHERE company_id = NEW.company_id AND id = NEW.to_store_id;
    SELECT coalesce(max(route_no), 0) + 1 INTO NEW.route_no
      FROM inv.transfers
     WHERE company_id = NEW.company_id AND from_store_id = NEW.from_store_id AND to_store_id = NEW.to_store_id;
    NEW.transfer_code := 'ST-' || v_from || '-' || v_to || '-' || lpad(NEW.route_no::text, greatest(3, length(NEW.route_no::text)), '0');
    RETURN NEW;
END $$;

CREATE TRIGGER trg_transfer_code BEFORE INSERT ON inv.transfers FOR EACH ROW EXECUTE FUNCTION inv.assign_transfer_code();

ALTER TABLE inv.transfers ALTER COLUMN route_no SET NOT NULL;
ALTER TABLE inv.transfers ALTER COLUMN transfer_code SET NOT NULL;
ALTER TABLE inv.transfers ADD CONSTRAINT transfers_code_key UNIQUE (company_id, transfer_code);
