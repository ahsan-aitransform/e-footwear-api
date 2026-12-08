-- Rolls back 1525. Fails, and changes nothing, once a sale has been paid with a method the owner created.
ALTER TABLE sales.payments DROP CONSTRAINT payments_method_check;
ALTER TABLE sales.payments ADD CONSTRAINT payments_method_check CHECK (method IN ('CASH', 'CARD', 'BANK_TRANSFER', 'CHEQUE', 'ONLINE'));

DO $migration$
DECLARE
    v_old constant text := $$!~ '^[A-Z0-9_]{2,30}$'$$;
    v_new constant text := $$NOT IN ('CASH', 'CARD', 'BANK_TRANSFER', 'CHEQUE', 'ONLINE')$$;
    f record;
BEGIN
    FOR f IN SELECT p.oid FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
              WHERE n.nspname = 'sales' AND p.prokind = 'f' AND position(v_old IN p.prosrc) > 0
    LOOP
        EXECUTE replace(pg_get_functiondef(f.oid), v_old, v_new);
    END LOOP;
END
$migration$;
