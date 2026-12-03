-- 1520 Purchase Return: goods go back to a vendor. The stock of the store goes down at its average cost and the vendor is credited with the same value
-- (the existing trigger of purch.invoices books Dr vendors / Cr stock). The return is a purch.invoices row of type RETURN with negative amounts.
-- There is no New Purchase screen yet, so a return is not tied to an original purchase line: it is a return of stock the store holds.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
ALTER TABLE purch.invoices ADD COLUMN IF NOT EXISTS note text;
ALTER TABLE purch.invoices ADD COLUMN IF NOT EXISTS client_transaction_id uuid;
CREATE UNIQUE INDEX IF NOT EXISTS ux_purch_invoices_client_transaction
    ON purch.invoices (company_id, client_transaction_id) WHERE client_transaction_id IS NOT NULL;

CREATE OR REPLACE FUNCTION purch.post_purchase_return(
    p_company uuid, p_store uuid, p_vendor uuid, p_return_date date, p_client_transaction uuid,
    p_reference text, p_note text, p_lines jsonb)
RETURNS uuid
LANGUAGE plpgsql
AS $function$
DECLARE
    v_existing  uuid;
    v_invoice   uuid := uuidv7();
    v_invoice_no bigint;
    v_today     date;
    v_count     int;
    e           record;
    v_qty       numeric;
    v_cost      numeric;
    v_unit      bigint;
    v_amount    bigint;
    v_total     bigint := 0;
BEGIN
    PERFORM inv.ensure_permission(p_company, 'PURCHASE_CREATE', 'You are not allowed to return goods to a vendor.');
    IF p_client_transaction IS NULL THEN
        RAISE EXCEPTION 'a client transaction id is required' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended('purch.client_transaction:' || p_client_transaction::text, 0));
    SELECT id INTO v_existing FROM purch.invoices WHERE company_id = p_company AND client_transaction_id = p_client_transaction;
    IF v_existing IS NOT NULL THEN
        RETURN v_existing;
    END IF;

    IF p_store IS NULL THEN
        RAISE EXCEPTION 'choose the store the goods go back from' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM 1 FROM core.stores WHERE company_id = p_company AND id = p_store AND is_active;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'the store was not found or is not active' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM 1 FROM contacts.vendors WHERE company_id = p_company AND id = p_vendor AND NOT is_deleted;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'choose the vendor the goods go back to' USING ERRCODE = 'check_violation';
    END IF;
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_today FROM platform.companies c WHERE c.id = p_company;
    IF p_return_date IS NULL OR p_return_date > v_today THEN
        RAISE EXCEPTION 'the return date cannot be in the future' USING ERRCODE = 'check_violation';
    END IF;
    IF p_lines IS NULL OR jsonb_typeof(p_lines) <> 'array' OR jsonb_array_length(p_lines) < 1 THEN
        RAISE EXCEPTION 'add at least one item to return' USING ERRCODE = 'check_violation';
    END IF;
    v_count := jsonb_array_length(p_lines);
    IF v_count > 200 THEN
        RAISE EXCEPTION 'a purchase return can have at most 200 lines' USING ERRCODE = 'check_violation';
    END IF;
    IF (SELECT count(DISTINCT x->>'variantId') FROM jsonb_array_elements(p_lines) x) <> v_count THEN
        RAISE EXCEPTION 'each size can appear only once in a purchase return' USING ERRCODE = 'check_violation';
    END IF;
    IF length(COALESCE(p_reference, '')) > 100 OR length(COALESCE(p_note, '')) > 500 THEN
        RAISE EXCEPTION 'the reference or the note is too long' USING ERRCODE = 'check_violation';
    END IF;

    v_invoice_no := core.next_number(p_company, p_store, 'PURCHASE_RETURN_INVOICE');
    INSERT INTO purch.invoices (company_id, id, store_id, doc_type, invoice_no, vendor_bill_no, vendor_id, bill_date, status, created_by, note, client_transaction_id)
    VALUES (p_company, v_invoice, p_store, 'RETURN', v_invoice_no, NULLIF(btrim(p_reference), ''), p_vendor, p_return_date, 'POSTED',
            core.current_user_id(), NULLIF(btrim(p_note), ''), p_client_transaction);

    -- stock out in ascending size order (one lock order for every request), at the average cost of the store
    FOR e IN
        SELECT x.ord::int AS line_no, (x.elem ->> 'variantId')::uuid AS variant_id, (x.elem ->> 'quantity')::numeric AS qty
          FROM jsonb_array_elements(p_lines) WITH ORDINALITY AS x(elem, ord)
         ORDER BY (x.elem ->> 'variantId')::uuid
    LOOP
        v_qty := e.qty;
        IF v_qty IS NULL OR v_qty <= 0 OR v_qty <> round(v_qty, 3) THEN
            RAISE EXCEPTION 'line %: the returned quantity must be above zero with at most 3 decimals', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        PERFORM 1 FROM catalog.variants WHERE company_id = p_company AND id = e.variant_id;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'line %: the item was not found', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        v_cost := inv.post_stock_move(p_company, p_store, e.variant_id, -v_qty, 'PURCHASE_RETURN', v_invoice, NULL, p_return_date);
        v_unit := core.round_money(p_company, v_cost);
        v_amount := -core.round_money(p_company, v_qty * v_cost);
        v_total := v_total + v_amount;
        INSERT INTO purch.invoice_lines (company_id, invoice_id, line_no, variant_id, qty, unit_cost, sale_price, line_amount)
        VALUES (p_company, v_invoice, e.line_no, e.variant_id, -v_qty, v_unit, 0, v_amount);
    END LOOP;

    UPDATE purch.invoices SET gross_amount = v_total, net_amount = v_total WHERE company_id = p_company AND id = v_invoice;
    RETURN v_invoice;
END $function$;

GRANT EXECUTE ON FUNCTION purch.post_purchase_return(uuid, uuid, uuid, date, uuid, text, text, jsonb) TO pos_app;
