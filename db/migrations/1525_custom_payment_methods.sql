-- 1525: the company owner creates payment methods (JazzCash, EasyPaisa ...), so a sale payment is no longer limited to five fixed codes.
-- Which codes a company offers is checked by the API against its settings; the database only checks the shape of the code.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
ALTER TABLE sales.payments DROP CONSTRAINT payments_method_check;
ALTER TABLE sales.payments ADD CONSTRAINT payments_method_check CHECK (method ~ '^[A-Z0-9_]{2,30}$');

DO $migration$
DECLARE
    v_old constant text := $$NOT IN ('CASH', 'CARD', 'BANK_TRANSFER', 'CHEQUE', 'ONLINE')$$;
    v_new constant text := $$!~ '^[A-Z0-9_]{2,30}$'$$;
    f record;
    v_changed int := 0;
BEGIN
    FOR f IN SELECT p.oid FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
              WHERE n.nspname = 'sales' AND p.prokind = 'f' AND position(v_old IN p.prosrc) > 0
    LOOP
        EXECUTE replace(pg_get_functiondef(f.oid), v_old, v_new);
        v_changed := v_changed + 1;
    END LOOP;
    IF v_changed = 0 THEN
        RAISE EXCEPTION 'no sales function with the fixed payment method list was found';
    END IF;
END
$migration$;
