-- Reverts 1510. Customer codes are generated again (they are not the old numbers) and the balances are summed again from the journal.
ALTER TABLE contacts.customers ADD COLUMN code text;

CREATE OR REPLACE FUNCTION contacts.next_code(p_company uuid)
 RETURNS text
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_value     bigint;
    v_candidate text;
BEGIN
    LOOP
        INSERT INTO contacts.code_counters (company_id, last_value) VALUES (p_company, 1)
        ON CONFLICT (company_id) DO UPDATE SET last_value = contacts.code_counters.last_value + 1
        RETURNING last_value INTO v_value;
        IF v_value > 99999 THEN
            RAISE EXCEPTION 'no free codes left for company %', p_company USING ERRCODE = 'check_violation';
        END IF;
        v_candidate := '103' || lpad(v_value::text, 5, '0');
        -- skip a code that was typed by hand or imported earlier
        EXIT WHEN NOT EXISTS (SELECT 1 FROM contacts.customers x WHERE x.company_id = p_company AND x.code = v_candidate)
              AND NOT EXISTS (SELECT 1 FROM contacts.vendors x WHERE x.company_id = p_company AND x.code = v_candidate)
              AND NOT EXISTS (SELECT 1 FROM contacts.staff x WHERE x.company_id = p_company AND x.code = v_candidate);
    END LOOP;
    RETURN v_candidate;
END $function$;

UPDATE contacts.customers SET code = 'WALKIN' WHERE is_walk_in;
DO $$
DECLARE
    r record;
BEGIN
    FOR r IN SELECT company_id, id FROM contacts.customers WHERE code IS NULL ORDER BY company_id, created_at, id LOOP
        UPDATE contacts.customers SET code = contacts.next_code(r.company_id) WHERE company_id = r.company_id AND id = r.id;
    END LOOP;
END $$;
SET CONSTRAINTS ALL IMMEDIATE;
ALTER TABLE contacts.customers ALTER COLUMN code SET NOT NULL;
CREATE UNIQUE INDEX ux_customers_code ON contacts.customers (company_id, code) WHERE NOT is_deleted;

CREATE TABLE contacts.customer_balances (
    company_id      uuid        NOT NULL REFERENCES platform.companies (id),
    customer_id     uuid        NOT NULL,
    debit_total     core.money  NOT NULL DEFAULT 0,
    credit_total    core.money  NOT NULL DEFAULT 0,
    balance         core.money  GENERATED ALWAYS AS ((debit_total)::bigint - (credit_total)::bigint) STORED,
    last_entry_date date,
    updated_at      timestamptz NOT NULL DEFAULT now(),
    change_seq      bigint      NOT NULL DEFAULT nextval('core.change_seq'),
    PRIMARY KEY (company_id, customer_id),
    FOREIGN KEY (company_id, customer_id) REFERENCES contacts.customers (company_id, id)
);
INSERT INTO contacts.customer_balances (company_id, customer_id, debit_total, credit_total, last_entry_date)
SELECT company_id, customer_id, sum(debit), sum(credit), max(entry_date)
  FROM acct.journal_lines WHERE customer_id IS NOT NULL GROUP BY company_id, customer_id;
CREATE TRIGGER trg_seq BEFORE UPDATE ON contacts.customer_balances FOR EACH ROW EXECUTE FUNCTION core.bump_change_seq();
SELECT core.enable_rls('contacts.customer_balances'::regclass, false);
GRANT SELECT, INSERT, UPDATE ON contacts.customer_balances TO pos_app;

CREATE OR REPLACE FUNCTION acct.apply_line_to_balances()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    INSERT INTO acct.account_month_balances (company_id, store_id, account_id, period_start, debit, credit)
    VALUES (NEW.company_id, NEW.store_id, NEW.account_id,
            date_trunc('month', NEW.entry_date)::date, NEW.debit, NEW.credit)
    ON CONFLICT (company_id, store_id, account_id, period_start)
    DO UPDATE SET debit  = acct.account_month_balances.debit  + EXCLUDED.debit,
                  credit = acct.account_month_balances.credit + EXCLUDED.credit;
    IF NEW.customer_id IS NOT NULL THEN
        INSERT INTO contacts.customer_balances (company_id, customer_id, debit_total, credit_total, last_entry_date)
        VALUES (NEW.company_id, NEW.customer_id, NEW.debit, NEW.credit, NEW.entry_date)
        ON CONFLICT (company_id, customer_id)
        DO UPDATE SET debit_total     = contacts.customer_balances.debit_total  + EXCLUDED.debit_total,
                      credit_total    = contacts.customer_balances.credit_total + EXCLUDED.credit_total,
                      last_entry_date = GREATEST(contacts.customer_balances.last_entry_date, EXCLUDED.last_entry_date),
                      updated_at      = now();
    END IF;
    IF NEW.vendor_id IS NOT NULL THEN
        INSERT INTO contacts.vendor_balances (company_id, vendor_id, debit_total, credit_total, last_entry_date)
        VALUES (NEW.company_id, NEW.vendor_id, NEW.debit, NEW.credit, NEW.entry_date)
        ON CONFLICT (company_id, vendor_id)
        DO UPDATE SET debit_total     = contacts.vendor_balances.debit_total  + EXCLUDED.debit_total,
                      credit_total    = contacts.vendor_balances.credit_total + EXCLUDED.credit_total,
                      last_entry_date = GREATEST(contacts.vendor_balances.last_entry_date, EXCLUDED.last_entry_date),
                      updated_at      = now();
    END IF;
    IF NEW.staff_id IS NOT NULL THEN
        INSERT INTO contacts.staff_balances (company_id, staff_id, debit_total, credit_total, last_entry_date)
        VALUES (NEW.company_id, NEW.staff_id, NEW.debit, NEW.credit, NEW.entry_date)
        ON CONFLICT (company_id, staff_id)
        DO UPDATE SET debit_total     = contacts.staff_balances.debit_total  + EXCLUDED.debit_total,
                      credit_total    = contacts.staff_balances.credit_total + EXCLUDED.credit_total,
                      last_entry_date = GREATEST(contacts.staff_balances.last_entry_date, EXCLUDED.last_entry_date),
                      updated_at      = now();
    END IF;
    RETURN NULL;
END $function$;

CREATE OR REPLACE FUNCTION platform.on_company_created()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    PERFORM set_config('app.company_id', NEW.id::text, true);
    PERFORM set_config('app.all_stores', 'on', true);
    INSERT INTO core.stores (company_id, id, code, name, is_head_office)
    VALUES (NEW.id, '00000000-0000-0000-0000-000000000000'::uuid, 'HO', 'Head Office', true);
    INSERT INTO integ.channels (company_id, code, name, kind, is_active) VALUES
        (NEW.id, 'POS',     'Store POS', 'STORE_POS', true),
        (NEW.id, 'SHOPIFY', 'Shopify',   'ONLINE',    false);
    PERFORM acct.seed_default_chart(NEW.id);
    INSERT INTO contacts.customers (company_id, code, name)
    VALUES (NEW.id, 'WALKIN', 'Cash Sale');
    RETURN NULL;
END $function$;

CREATE OR REPLACE FUNCTION acct.post_opening_balance(p_company uuid, p_account uuid, p_contact_kind text, p_contact_id uuid, p_store uuid, p_debit core.money, p_credit core.money, p_entry_date date)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_head_office  CONSTANT uuid := '00000000-0000-0000-0000-000000000000';
    v_account      acct.accounts%ROWTYPE;
    v_target       uuid;
    v_store        uuid;
    v_source       uuid;
    v_equity       uuid;
    v_live         acct.journal_entries%ROWTYPE;
    v_live_debit   core.money;
    v_live_credit  core.money;
    v_entry        uuid;
    v_line         int := 1;
BEGIN
    PERFORM sec.require_permission(p_company, core.current_user_id(), 'OPENING_BALANCE');
    IF (p_account IS NULL) = (p_contact_id IS NULL) THEN
        RAISE EXCEPTION 'name exactly one of account or contact for an opening balance' USING ERRCODE = 'check_violation';
    END IF;
    p_debit := COALESCE(p_debit, 0);
    p_credit := COALESCE(p_credit, 0);
    IF p_debit < 0 OR p_credit < 0 OR (p_debit > 0 AND p_credit > 0) THEN
        RAISE EXCEPTION 'an opening balance is either a debit or a credit amount, never both' USING ERRCODE = 'check_violation';
    END IF;
    p_entry_date := COALESCE(p_entry_date, CURRENT_DATE);
    IF p_contact_id IS NOT NULL THEN
        PERFORM 1 WHERE acct.contact_exists(p_company, p_contact_kind, p_contact_id);
        IF NOT FOUND THEN
            RAISE EXCEPTION 'contact % not found', p_contact_id USING ERRCODE = 'no_data_found';
        END IF;
        v_target := acct.role_account(p_company, 'SUBLEDGER_CONTROL');
        v_store  := COALESCE(p_store, v_head_office);
        v_source := p_contact_id;
    ELSE
        SELECT * INTO v_account FROM acct.accounts a WHERE a.company_id = p_company AND a.id = p_account;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'account % not found', p_account USING ERRCODE = 'no_data_found';
        END IF;
        IF NOT v_account.is_active OR NOT v_account.is_postable OR v_account.is_subledger_control THEN
            RAISE EXCEPTION 'account % cannot hold an opening balance (inactive, not postable or the subledger control account)', v_account.code
                USING ERRCODE = 'check_violation';
        END IF;
        IF v_account.system_role IN ('STOCK', 'TRANSIT', 'OPENING_EQUITY') THEN
            RAISE EXCEPTION 'account % (%) is managed by the system: enter opening stock through inventory', v_account.code, v_account.system_role
                USING ERRCODE = 'check_violation';
        END IF;
        v_target := v_account.id;
        v_store  := v_account.store_id;
        v_source := v_account.id;
    END IF;
    v_equity := acct.role_account(p_company, 'OPENING_EQUITY');
    -- The live opening entry of this account or contact: an opening entry that has not been reversed yet.
    SELECT e.* INTO v_live
      FROM acct.journal_entries e
     WHERE e.company_id = p_company AND e.source_type = 'OPENING' AND e.source_id = v_source AND e.reversal_of IS NULL
       AND NOT EXISTS (SELECT 1 FROM acct.journal_entries r WHERE r.company_id = e.company_id AND r.reversal_of = e.id)
     ORDER BY e.posted_at DESC
     LIMIT 1;
    IF FOUND THEN
        SELECT COALESCE(sum(l.debit), 0), COALESCE(sum(l.credit), 0) INTO v_live_debit, v_live_credit
          FROM acct.journal_lines l
         WHERE l.company_id = p_company AND l.entry_id = v_live.id AND l.entry_date = v_live.entry_date
           AND l.account_id = v_target AND ((p_contact_kind = 'CUSTOMER' AND l.customer_id = p_contact_id)
               OR (p_contact_kind = 'VENDOR' AND l.vendor_id = p_contact_id)
               OR (p_contact_kind = 'STAFF' AND l.staff_id = p_contact_id)
               OR (p_contact_id IS NULL AND l.customer_id IS NULL AND l.vendor_id IS NULL AND l.staff_id IS NULL));
        IF v_live_debit = p_debit AND v_live_credit = p_credit AND v_live.entry_date = p_entry_date AND v_live.store_id = v_store THEN
            RETURN v_live.id;     -- nothing changed: saving the same screen twice posts nothing twice
        END IF;
        PERFORM acct.reverse_entry(p_company, v_live.id, 'OPENING_REVERSAL', v_source, 'Opening balance replaced');
    END IF;
    IF p_debit = 0 AND p_credit = 0 THEN
        RETURN NULL;
    END IF;
    INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
    VALUES (p_company, p_entry_date, v_store, 'OPENING', v_source, 'Opening balance', core.current_user_id())
    RETURNING id INTO v_entry;
    v_line := acct.add_line(p_company, v_entry, p_entry_date, v_line, v_store, v_target, p_contact_kind, p_contact_id, p_debit, p_credit, 'Opening balance');
    v_line := acct.add_line(p_company, v_entry, p_entry_date, v_line, v_store, v_equity, NULL, NULL, p_credit, p_debit, 'Opening balance equity');
    RETURN v_entry;
END $function$;

CREATE OR REPLACE FUNCTION sales.post_return_invoice(p_company uuid, p_store uuid, p_sale_date date, p_client_transaction uuid, p_customer uuid, p_description text, p_lines jsonb, p_device uuid DEFAULT NULL::uuid, p_keep_walkin_customer boolean DEFAULT false)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    c_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_existing   uuid;
    v_channel    uuid;
    v_invoice    uuid := uuidv7();
    v_invoice_no bigint;
    v_walkin     uuid;
    v_customer   uuid;
    v_first_original uuid;
    v_first_customer uuid;
    v_first_line_no  int;
    v_calculated jsonb := '[]'::jsonb;
    v_line_count int;
    e            record;
    o            record;
    v_qty        numeric;
    v_gross      bigint;
    v_net        bigint;
    v_cost       bigint;
    t_gross      bigint := 0;
    t_net        bigint := 0;
    t_cost       bigint := 0;
    v_condition  text;
BEGIN
    PERFORM sales.ensure_permission(p_company, 'SALE_RETURN', 'You are not allowed to process returns.');
    IF p_client_transaction IS NULL THEN
        RAISE EXCEPTION 'a client transaction id is required' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended('sales.client_transaction:' || p_client_transaction::text, 0));
    SELECT id INTO v_existing FROM sales.invoices WHERE company_id = p_company AND device_sale_uuid = p_client_transaction;
    IF v_existing IS NOT NULL THEN
        RETURN v_existing;
    END IF;
    IF p_store IS NULL OR p_store = c_head_office THEN
        RAISE EXCEPTION 'choose the store that takes the goods back' USING ERRCODE = 'check_violation';
    END IF;
    IF p_sale_date IS NULL THEN
        RAISE EXCEPTION 'the return needs a date' USING ERRCODE = 'check_violation';
    END IF;
    IF p_lines IS NULL OR jsonb_typeof(p_lines) <> 'array' OR jsonb_array_length(p_lines) < 1 THEN
        RAISE EXCEPTION 'add at least one returned item' USING ERRCODE = 'check_violation';
    END IF;
    v_line_count := jsonb_array_length(p_lines);
    IF v_line_count > 200 THEN
        RAISE EXCEPTION 'a return can have at most 200 lines' USING ERRCODE = 'check_violation';
    END IF;
    SELECT id INTO v_channel FROM integ.channels WHERE company_id = p_company AND code = 'POS' AND is_active;
    IF v_channel IS NULL THEN
        RAISE EXCEPTION 'the POS sales channel of this company is not active' USING ERRCODE = 'check_violation';
    END IF;
    SELECT id INTO v_walkin FROM contacts.customers WHERE company_id = p_company AND code = 'WALKIN' AND NOT is_deleted;
    IF p_device IS NOT NULL THEN
        PERFORM 1 FROM core.devices WHERE company_id = p_company AND id = p_device AND store_id = p_store AND is_active;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'the POS terminal does not belong to this store or is not active' USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    -- the same original line named twice in one request: the two quantities together may not pass what is still returnable
    -- (the trigger of the line table only sees one row at a time, so this is checked here for the whole request)
    PERFORM 1
       FROM (SELECT (x.elem ->> 'originalLineId')::uuid AS original_line_id, sum((x.elem ->> 'quantity')::numeric) AS requested
               FROM jsonb_array_elements(p_lines) AS x(elem) GROUP BY 1) q
       JOIN sales.invoice_lines sl ON sl.company_id = p_company AND sl.id = q.original_line_id
      WHERE q.requested > sl.qty - COALESCE((SELECT sum(-rl.qty) FROM sales.invoice_lines rl
                                               JOIN sales.invoices ri ON ri.company_id = rl.company_id AND ri.id = rl.invoice_id
                                              WHERE rl.company_id = sl.company_id AND rl.original_line_id = sl.id
                                                AND rl.original_line_sale_date = sl.sale_date AND ri.status = 'POSTED'), 0);
    IF FOUND THEN
        RAISE EXCEPTION 'the returned quantity of an item is more than was sold and not yet returned' USING ERRCODE = 'check_violation';
    END IF;
    -- pass 1: check every returned line against its original sale line and put the goods back, in ascending variant order
    FOR e IN
        SELECT x.ord::int AS line_no, x.elem AS elem, oi.variant_id AS ordering_variant
          FROM jsonb_array_elements(p_lines) WITH ORDINALITY AS x(elem, ord)
          LEFT JOIN sales.invoice_lines oi ON oi.company_id = p_company AND oi.id = (x.elem ->> 'originalLineId')::uuid
         ORDER BY oi.variant_id, x.ord
    LOOP
        SELECT il.*, i.status AS invoice_status, i.store_id AS invoice_store_id, i.doc_type AS invoice_doc_type, i.invoice_no AS original_invoice_no,
               i.customer_id AS invoice_customer
          INTO o
          FROM sales.invoice_lines il
          JOIN sales.invoices i ON i.company_id = il.company_id AND i.id = il.invoice_id
         WHERE il.company_id = p_company AND il.id = (e.elem ->> 'originalLineId')::uuid;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'line %: the sale line being returned was not found', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        IF o.invoice_doc_type <> 'SALE' OR o.invoice_status <> 'POSTED' THEN
            RAISE EXCEPTION 'line %: only items of a posted sale invoice can be returned (invoice % is %)', e.line_no, o.original_invoice_no,
                CASE WHEN o.invoice_status = 'VOID' THEN 'void' ELSE 'not a sale' END USING ERRCODE = 'check_violation';
        END IF;
        IF o.invoice_store_id <> p_store THEN
            RAISE EXCEPTION 'line %: invoice % was made in another store; goods are returned to the store that sold them (returns at another store need a business decision)',
                e.line_no, o.original_invoice_no USING ERRCODE = 'check_violation';
        END IF;
        v_qty := (e.elem ->> 'quantity')::numeric;
        IF v_qty IS NULL OR v_qty <= 0 OR v_qty <> round(v_qty, 3) THEN
            RAISE EXCEPTION 'line %: the returned quantity must be above zero with at most 3 decimals', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        v_condition := COALESCE(e.elem ->> 'itemCondition', 'SELLABLE');
        IF v_condition NOT IN ('SELLABLE', 'DAMAGED') THEN
            RAISE EXCEPTION 'line %: the item condition must be SELLABLE or DAMAGED', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        IF length(COALESCE(e.elem ->> 'reason', '')) > 200 THEN
            RAISE EXCEPTION 'line %: the return reason is too long (at most 200 characters)', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        -- stock back in at the cost the goods left with (average cost is recalculated by the stock function)
        PERFORM inv.post_stock_move(p_company, p_store, o.variant_id, v_qty, 'SALE_RETURN', v_invoice, o.unit_cost, p_sale_date);
        v_gross := -core.round_money(p_company, v_qty * o.list_price);
        v_net := -core.round_money(p_company, v_qty * o.unit_price);
        v_cost := -core.round_money(p_company, o.cost_amount * v_qty / o.qty);
        t_gross := t_gross + v_gross;
        t_net := t_net + v_net;
        t_cost := t_cost + v_cost;
        -- the header names the original invoice of the first line the cashier entered; every line keeps its own original line
        IF v_first_original IS NULL OR e.line_no < v_first_line_no THEN
            v_first_original := o.invoice_id;
            v_first_customer := o.invoice_customer;
            v_first_line_no := e.line_no;
        END IF;
        v_calculated := v_calculated || jsonb_build_object(
            'line_no', e.line_no, 'id', uuidv7(), 'variant_id', o.variant_id, 'product_id', o.product_id, 'category_id', o.category_id,
            'department_id', o.department_id, 'brand_id', o.brand_id, 'season_id', o.season_id, 'gender_id', o.gender_id, 'color_id', o.color_id,
            'size_group_id', o.size_group_id, 'product_type_id', o.product_type_id, 'salesman_staff_id', o.salesman_staff_id,
            'price_band_id', o.price_band_id, 'qty', -v_qty, 'list_price', o.list_price, 'unit_price', o.unit_price,
            'discount_source', o.discount_source, 'rule_id', o.rule_id, 'conflict_group_id', o.conflict_group_id, 'bundle_id', o.bundle_id,
            'discount_amount', v_gross - v_net, 'net_amount', v_net, 'unit_cost', o.unit_cost, 'cost_amount', v_cost,
            'original_line_id', o.id, 'original_line_sale_date', o.sale_date,
            'reason', NULLIF(btrim(e.elem ->> 'reason'), ''), 'item_condition', v_condition);
    END LOOP;
    -- the credit goes to the chosen customer, else to the customer of the sale; "Cash Sale" (the walk-in) is no account to credit
    v_customer := COALESCE(p_customer, v_first_customer);
    IF v_customer IS NOT NULL THEN
        PERFORM 1 FROM contacts.customers WHERE company_id = p_company AND id = v_customer AND NOT is_deleted AND status = 'ACTIVE';
        IF NOT FOUND THEN
            RAISE EXCEPTION 'the customer was not found or is not an active customer' USING ERRCODE = 'check_violation';
        END IF;
        IF v_customer = v_walkin AND NOT p_keep_walkin_customer THEN
            v_customer := NULL;
        END IF;
    END IF;
    v_invoice_no := core.next_number(p_company, p_store, 'SALE_RETURN_INVOICE');
    INSERT INTO sales.invoices (company_id, id, store_id, channel_id, doc_type, invoice_no, sale_date, device_id, device_sale_uuid, occurred_at,
                                original_invoice_id, customer_id, salesman_staff_id,
                                gross_amount, line_discount_amount, bill_discount_amount, taxable_amount, tax_amount, net_amount,
                                paid_amount, change_amount, credit_amount, cost_amount, created_by)
    VALUES (p_company, v_invoice, p_store, v_channel, 'RETURN', v_invoice_no, p_sale_date, p_device, p_client_transaction, now(),
            v_first_original, v_customer,
            (SELECT salesman_staff_id FROM sales.invoices WHERE company_id = p_company AND id = v_first_original),
            t_gross, t_gross - t_net, 0, t_net, 0, t_net,
            0, 0, 0, t_cost, core.current_user_id());
    INSERT INTO sales.invoice_lines (company_id, id, invoice_id, line_no, store_id, channel_id, sale_date, doc_type, variant_id, product_id,
                                     category_id, department_id, brand_id, season_id, gender_id, color_id, size_group_id, product_type_id,
                                     salesman_staff_id, price_band_id, qty, list_price, unit_price, discount_source, rule_id, conflict_group_id, bundle_id,
                                     discount_amount, tax_rate, taxable_amount, tax_amount, net_amount, unit_cost, cost_amount,
                                     original_line_id, original_line_sale_date)
    SELECT p_company, r.id, v_invoice, r.line_no, p_store, v_channel, p_sale_date, 'RETURN', r.variant_id, r.product_id,
           r.category_id, r.department_id, r.brand_id, r.season_id, r.gender_id, r.color_id, r.size_group_id, r.product_type_id,
           r.salesman_staff_id, r.price_band_id, r.qty, r.list_price, r.unit_price, r.discount_source, r.rule_id, r.conflict_group_id, r.bundle_id,
           r.discount_amount, 0, r.net_amount, 0, r.net_amount, r.unit_cost, r.cost_amount,
           r.original_line_id, r.original_line_sale_date
      FROM jsonb_to_recordset(v_calculated) AS r(line_no int, id uuid, variant_id uuid, product_id uuid, category_id uuid, department_id uuid,
                                                  brand_id uuid, season_id uuid, gender_id uuid, color_id uuid, size_group_id uuid, product_type_id uuid,
                                                  salesman_staff_id uuid, price_band_id uuid, qty numeric, list_price bigint, unit_price bigint,
                                                  discount_source text, rule_id uuid, conflict_group_id uuid, bundle_id uuid, discount_amount bigint,
                                                  net_amount bigint, unit_cost numeric, cost_amount bigint, original_line_id uuid,
                                                  original_line_sale_date date)
     ORDER BY r.line_no;
    INSERT INTO sales.invoice_line_extras (company_id, line_id, line_sale_date, store_id, return_reason, item_condition)
    SELECT p_company, r.id, p_sale_date, p_store, r.reason, r.item_condition
      FROM jsonb_to_recordset(v_calculated) AS r(id uuid, reason text, item_condition text);
    IF NULLIF(btrim(p_description), '') IS NOT NULL THEN
        INSERT INTO sales.invoice_extras (company_id, invoice_id, store_id, description)
        VALUES (p_company, v_invoice, p_store, NULLIF(btrim(p_description), ''));
    END IF;
    RETURN v_invoice;
END $function$;

DROP FUNCTION sales.post_sale_invoice(uuid,uuid,date,uuid,uuid,uuid,text,text,uuid,text,jsonb,jsonb,core.money,text,text,uuid,text,bigint);

CREATE OR REPLACE FUNCTION sales.post_sale_invoice(p_company uuid, p_store uuid, p_sale_date date, p_client_transaction uuid, p_customer uuid, p_salesman uuid, p_walkin_name text, p_walkin_mobile text, p_device uuid, p_description text, p_lines jsonb, p_payments jsonb, p_change core.money, p_price_change_permission text, p_discount_permission text, p_replaces_invoice uuid DEFAULT NULL::uuid, p_replace_reason text DEFAULT NULL::text, p_allow_walkin_credit boolean DEFAULT false)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    c_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_existing      uuid;
    v_channel       uuid;
    v_invoice       uuid := uuidv7();
    v_invoice_no    bigint;
    v_daily_bill    integer;
    v_walkin        uuid;
    v_max_manual    numeric;
    v_calculated    jsonb := '[]'::jsonb;
    v_line_count    int;
    e               record;
    v           record;
    p               record;
    v_qty           numeric;
    v_input_price   bigint;
    v_type          text;
    v_value         numeric;
    v_engine_applies boolean;
    v_expected      bigint;
    v_per_unit      bigint;
    v_charged       bigint;
    v_source        text;
    v_on_hand       numeric;
    v_unit_cost     numeric;
    v_gross         bigint;
    v_net           bigint;
    v_cost          bigint;
    t_gross         bigint := 0;
    t_net           bigint := 0;
    t_cost          bigint := 0;
    t_discount      bigint := 0;
    v_applied       bigint := 0;
    v_cash_applied  bigint := 0;
    v_paid          bigint;
    v_credit        bigint;
    v_pay_count     int := 0;
BEGIN
    PERFORM sales.ensure_permission(p_company, 'SALE_CREATE', 'You are not allowed to create sales.');
    IF p_client_transaction IS NULL THEN
        RAISE EXCEPTION 'a client transaction id is required' USING ERRCODE = 'check_violation';
    END IF;
    -- two simultaneous requests with the same client transaction id are serialised here; the second one finds the first one's invoice
    PERFORM pg_advisory_xact_lock(hashtextextended('sales.client_transaction:' || p_client_transaction::text, 0));
    SELECT id INTO v_existing FROM sales.invoices WHERE company_id = p_company AND device_sale_uuid = p_client_transaction;
    IF v_existing IS NOT NULL THEN
        RETURN v_existing;
    END IF;
    IF p_store IS NULL OR p_store = c_head_office THEN
        RAISE EXCEPTION 'choose the store that makes the sale' USING ERRCODE = 'check_violation';
    END IF;
    IF p_sale_date IS NULL THEN
        RAISE EXCEPTION 'the sale needs a date' USING ERRCODE = 'check_violation';
    END IF;
    IF p_lines IS NULL OR jsonb_typeof(p_lines) <> 'array' THEN
        RAISE EXCEPTION 'the sale has no items' USING ERRCODE = 'check_violation';
    END IF;
    v_line_count := jsonb_array_length(p_lines);
    IF v_line_count < 1 THEN
        RAISE EXCEPTION 'add at least one item to the sale' USING ERRCODE = 'check_violation';
    END IF;
    IF v_line_count > 200 THEN
        RAISE EXCEPTION 'a sale can have at most 200 lines' USING ERRCODE = 'check_violation';
    END IF;
    SELECT id INTO v_channel FROM integ.channels WHERE company_id = p_company AND code = 'POS' AND is_active;
    IF v_channel IS NULL THEN
        RAISE EXCEPTION 'the POS sales channel of this company is not active' USING ERRCODE = 'check_violation';
    END IF;
    SELECT id INTO v_walkin FROM contacts.customers WHERE company_id = p_company AND code = 'WALKIN' AND NOT is_deleted;
    IF p_customer IS NOT NULL THEN
        PERFORM 1 FROM contacts.customers WHERE company_id = p_company AND id = p_customer AND NOT is_deleted AND status = 'ACTIVE';
        IF NOT FOUND THEN
            RAISE EXCEPTION 'the customer was not found or is not an active customer' USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    IF p_salesman IS NOT NULL THEN
        PERFORM 1 FROM contacts.staff WHERE company_id = p_company AND id = p_salesman AND NOT is_deleted AND status = 'ACTIVE';
        IF NOT FOUND THEN
            RAISE EXCEPTION 'the salesman was not found or is not an active staff member' USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    IF p_device IS NOT NULL THEN
        PERFORM 1 FROM core.devices WHERE company_id = p_company AND id = p_device AND store_id = p_store AND is_active;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'the POS terminal does not belong to this store or is not active' USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    IF COALESCE(p_change, 0) < 0 THEN
        RAISE EXCEPTION 'the cash returned cannot be negative' USING ERRCODE = 'check_violation';
    END IF;
    -- "void and re-enter": the old invoice is voided first (stock back, journal reversed), then the corrected one is posted, all in this transaction
    IF p_replaces_invoice IS NOT NULL THEN
        PERFORM 1 FROM sales.invoices WHERE company_id = p_company AND id = p_replaces_invoice AND doc_type = 'SALE';
        IF NOT FOUND THEN
            RAISE EXCEPTION 'the invoice to replace was not found or is not a sale' USING ERRCODE = 'check_violation';
        END IF;
        PERFORM sales.ensure_permission(p_company, 'INVOICE.VIEW_INVOICES.EDIT', 'You are not allowed to edit invoices.');
        PERFORM sales.void_invoice(p_company, p_replaces_invoice, p_replace_reason);
    END IF;
    SELECT (setting_values ->> 'maximumManualDiscountPercentage')::numeric INTO v_max_manual
      FROM core.company_settings WHERE company_id = p_company AND section_code = 'PROMOTION_POLICY';
    -- pass 1: price every line and take its stock out. Stock rows are locked in ascending variant order, so two sales cannot deadlock.
    FOR e IN
        SELECT x.ord::int AS line_no, x.elem AS elem
          FROM jsonb_array_elements(p_lines) WITH ORDINALITY AS x(elem, ord)
         ORDER BY (x.elem ->> 'variantId')::uuid, x.ord
    LOOP
        v_qty := (e.elem ->> 'quantity')::numeric;
        IF v_qty IS NULL OR v_qty <= 0 OR v_qty <> round(v_qty, 3) OR v_qty > 999999 THEN
            RAISE EXCEPTION 'line %: the quantity must be above zero with at most 3 decimals', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        v_input_price := (e.elem ->> 'unitPrice')::bigint;
        IF v_input_price IS NULL OR v_input_price < 0 THEN
            RAISE EXCEPTION 'line %: the price cannot be negative', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        SELECT va.id AS variant_id, va.product_id, va.color_id, va.size_group_id, va.size_code, va.barcode,
               pr.name AS product_name, pr.category_id, pr.department_id, pr.brand_id, pr.season_id, pr.gender_id, pr.product_type_id, pr.tax_rate,
               COALESCE(o.sale_price, vp.sale_price) AS shelf_price,
               ep.sale_price AS engine_price, ep.list_price AS engine_list_price, ep.rule_id AS engine_rule_id,
               COALESCE(ep.is_conflict, false) AS engine_conflict, ep.conflict_group_id AS engine_conflict_group, ep.valid_until AS engine_valid_until
          INTO v
          FROM catalog.variants va
          JOIN catalog.products pr ON pr.company_id = va.company_id AND pr.id = va.product_id
          JOIN catalog.variant_prices vp ON vp.company_id = va.company_id AND vp.variant_id = va.id
          LEFT JOIN catalog.store_price_overrides o ON o.company_id = va.company_id AND o.store_id = p_store AND o.variant_id = va.id
          LEFT JOIN promo.effective_prices ep ON ep.company_id = va.company_id AND ep.channel_id = v_channel AND ep.store_id = p_store AND ep.variant_id = va.id
         WHERE va.company_id = p_company AND va.id = (e.elem ->> 'variantId')::uuid
           AND NOT va.is_deleted AND va.status = 'ACTIVE' AND NOT pr.is_deleted AND pr.status = 'ACTIVE';
        IF NOT FOUND THEN
            RAISE EXCEPTION 'line %: the item was not found or is not for sale', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        IF v.tax_rate > 0 THEN
            RAISE EXCEPTION 'tax calculation is not configured: % has a tax rate of % percent, and the way tax is calculated has not been decided yet', v.product_name, trim_scale(v.tax_rate)
                USING ERRCODE = 'check_violation';
        END IF;
        -- the price the engine (promotions) says this item sells for, when it applies right now
        v_engine_applies := v.engine_rule_id IS NOT NULL AND NOT v.engine_conflict AND v.engine_list_price = v.shelf_price
                            AND (v.engine_valid_until IS NULL OR v.engine_valid_until > now());
        v_expected := CASE WHEN v_engine_applies THEN v.engine_price ELSE v.shelf_price END;
        IF v_input_price <> v_expected THEN
            PERFORM sales.ensure_permission(p_company, p_price_change_permission, 'You are not allowed to change the selling price.');
            PERFORM sales.ensure_permission(p_company, 'PRICE_CHANGE', 'You are not allowed to change the selling price.');
        END IF;
        v_type := COALESCE(e.elem ->> 'discountType', 'NONE');
        v_value := (e.elem ->> 'discountValue')::numeric;
        IF v_type = 'PERCENT' THEN
            IF v_value IS NULL OR v_value <= 0 OR v_value > 100 OR v_value <> round(v_value, 2) THEN
                RAISE EXCEPTION 'line %: the discount must be a percentage above 0 and up to 100 with at most 2 decimals', e.line_no USING ERRCODE = 'check_violation';
            END IF;
            v_per_unit := core.round_money(p_company, v_input_price * v_value / 100.0);
        ELSIF v_type = 'AMOUNT' THEN
            IF v_value IS NULL OR v_value <= 0 OR v_value <> trunc(v_value) THEN
                RAISE EXCEPTION 'line %: the discount must be a whole number of rupees above zero', e.line_no USING ERRCODE = 'check_violation';
            END IF;
            v_per_unit := v_value::bigint;
        ELSIF v_type = 'NONE' THEN
            v_per_unit := 0;
        ELSE
            RAISE EXCEPTION 'line %: unknown discount type %', e.line_no, v_type USING ERRCODE = 'check_violation';
        END IF;
        IF v_per_unit > v_input_price THEN
            RAISE EXCEPTION 'line %: the discount is more than the price', e.line_no USING ERRCODE = 'check_violation';
        END IF;
        IF v_per_unit > 0 THEN
            PERFORM sales.ensure_permission(p_company, p_discount_permission, 'You are not allowed to give a discount.');
            PERFORM sales.ensure_permission(p_company, 'DISCOUNT_MANUAL', 'You are not allowed to give a discount.');
            IF v_max_manual IS NOT NULL AND v_per_unit * 100.0 > v_input_price * v_max_manual THEN
                RAISE EXCEPTION 'line %: a manual discount may be at most % percent (company setting)', e.line_no, trim_scale(v_max_manual) USING ERRCODE = 'check_violation';
            END IF;
        END IF;
        v_charged := v_input_price - v_per_unit;
        IF v_charged > v.shelf_price THEN
            RAISE EXCEPTION 'line %: the price cannot be above the shelf price of %', e.line_no, v.shelf_price USING ERRCODE = 'check_violation';
        END IF;
        v_source := CASE WHEN v_charged = v.shelf_price THEN 'NONE'
                         WHEN v_engine_applies AND v_charged = v.engine_price THEN 'RULE'
                         ELSE 'MANUAL' END;
        SELECT COALESCE((SELECT qty_on_hand FROM inv.stock_balances
                          WHERE company_id = p_company AND store_id = p_store AND variant_id = v.variant_id), 0) INTO v_on_hand;
        IF v_on_hand < v_qty THEN
            RAISE EXCEPTION 'Not enough stock of % (size %): % on hand, % requested.', v.product_name, v.size_code, trim_scale(v_on_hand), trim_scale(v_qty)
                USING ERRCODE = 'check_violation';
        END IF;
        v_unit_cost := inv.post_stock_move(p_company, p_store, v.variant_id, -v_qty, 'SALE', v_invoice, NULL, p_sale_date);
        v_gross := core.round_money(p_company, v_qty * v.shelf_price);
        v_net := core.round_money(p_company, v_qty * v_charged);
        v_cost := core.round_money(p_company, v_qty * v_unit_cost);
        t_gross := t_gross + v_gross;
        t_net := t_net + v_net;
        t_cost := t_cost + v_cost;
        v_calculated := v_calculated || jsonb_build_object(
            'line_no', e.line_no, 'id', uuidv7(), 'variant_id', v.variant_id, 'product_id', v.product_id, 'category_id', v.category_id,
            'department_id', v.department_id, 'brand_id', v.brand_id, 'season_id', v.season_id, 'gender_id', v.gender_id, 'color_id', v.color_id,
            'size_group_id', v.size_group_id, 'product_type_id', v.product_type_id, 'qty', v_qty, 'list_price', v.shelf_price,
            'unit_price', v_charged, 'discount_source', v_source,
            'rule_id', CASE WHEN v_source = 'RULE' THEN v.engine_rule_id END,
            'conflict_group_id', v.engine_conflict_group,
            'discount_amount', v_gross - v_net, 'net_amount', v_net, 'unit_cost', v_unit_cost, 'cost_amount', v_cost);
    END LOOP;
    t_discount := t_gross - t_net;
    -- payments: what was kept in each account; the change is handed back out of the cash
    IF p_payments IS NOT NULL AND jsonb_typeof(p_payments) = 'array' THEN
        FOR p IN SELECT x.elem AS elem FROM jsonb_array_elements(p_payments) AS x(elem) LOOP
            v_pay_count := v_pay_count + 1;
            IF v_pay_count > 6 THEN
                RAISE EXCEPTION 'a sale can be paid with at most 6 payments' USING ERRCODE = 'check_violation';
            END IF;
            IF (p.elem ->> 'method') NOT IN ('CASH', 'CARD', 'BANK_TRANSFER', 'CHEQUE', 'ONLINE') THEN
                RAISE EXCEPTION 'unknown payment method %', p.elem ->> 'method' USING ERRCODE = 'check_violation';
            END IF;
            IF (p.elem ->> 'amount') IS NULL OR (p.elem ->> 'amount')::bigint <= 0 THEN
                RAISE EXCEPTION 'every payment needs an amount above zero' USING ERRCODE = 'check_violation';
            END IF;
            PERFORM 1 FROM acct.accounts a
             WHERE a.company_id = p_company AND a.id = (p.elem ->> 'paymentAccountId')::uuid AND a.is_active AND a.is_postable AND NOT a.is_subledger_control
               AND (a.system_role IN ('CASH', 'BANK') OR a.group_code IN ('101', '102'));
            IF NOT FOUND THEN
                RAISE EXCEPTION 'the payment account is not an active cash or bank account' USING ERRCODE = 'check_violation';
            END IF;
            v_applied := v_applied + (p.elem ->> 'amount')::bigint;
            IF p.elem ->> 'method' = 'CASH' THEN v_cash_applied := v_cash_applied + (p.elem ->> 'amount')::bigint; END IF;
        END LOOP;
    END IF;
    IF COALESCE(p_change, 0) > 0 AND v_cash_applied = 0 THEN
        RAISE EXCEPTION 'cash can only be returned when part of the payment is cash' USING ERRCODE = 'check_violation';
    END IF;
    v_paid := v_applied + COALESCE(p_change, 0);
    v_credit := t_net - v_applied;
    IF v_credit < 0 THEN
        RAISE EXCEPTION 'the payment (%) is more than the bill (%): enter the cash received and let the change be returned', v_applied, t_net
            USING ERRCODE = 'check_violation';
    END IF;
    IF v_credit > 0 AND (p_customer IS NULL OR (p_customer = v_walkin AND NOT p_allow_walkin_credit)) THEN
        RAISE EXCEPTION 'Part of the bill (%) is unpaid. Choose a customer to put it on credit, or take the full payment.', v_credit
            USING ERRCODE = 'check_violation';
    END IF;
    v_invoice_no := core.next_number(p_company, p_store, 'SALE_INVOICE');
    v_daily_bill := core.next_number(p_company, p_store, 'SALE_DAILY_BILL', p_sale_date)::int;
    INSERT INTO sales.invoices (company_id, id, store_id, channel_id, doc_type, invoice_no, sale_date, daily_bill_no, device_id, device_sale_uuid,
                                occurred_at, customer_id, salesman_staff_id, walkin_name, walkin_mobile,
                                gross_amount, line_discount_amount, bill_discount_amount, taxable_amount, tax_amount, net_amount,
                                paid_amount, change_amount, credit_amount, cost_amount, created_by)
    VALUES (p_company, v_invoice, p_store, v_channel, 'SALE', v_invoice_no, p_sale_date, v_daily_bill, p_device, p_client_transaction,
            now(), p_customer, p_salesman, NULLIF(btrim(p_walkin_name), ''), NULLIF(btrim(p_walkin_mobile), ''),
            t_gross, t_discount, 0, t_net, 0, t_net,
            v_paid, COALESCE(p_change, 0), v_credit, t_cost, core.current_user_id());
    INSERT INTO sales.invoice_lines (company_id, id, invoice_id, line_no, store_id, channel_id, sale_date, doc_type, variant_id, product_id,
                                     category_id, department_id, brand_id, season_id, gender_id, color_id, size_group_id, product_type_id,
                                     salesman_staff_id, qty, list_price, unit_price, discount_source, rule_id, conflict_group_id,
                                     discount_amount, tax_rate, taxable_amount, tax_amount, net_amount, unit_cost, cost_amount)
    SELECT p_company, r.id, v_invoice, r.line_no, p_store, v_channel, p_sale_date, 'SALE', r.variant_id, r.product_id,
           r.category_id, r.department_id, r.brand_id, r.season_id, r.gender_id, r.color_id, r.size_group_id, r.product_type_id,
           p_salesman, r.qty, r.list_price, r.unit_price, r.discount_source, r.rule_id, r.conflict_group_id,
           r.discount_amount, 0, r.net_amount, 0, r.net_amount, r.unit_cost, r.cost_amount
      FROM jsonb_to_recordset(v_calculated) AS r(line_no int, id uuid, variant_id uuid, product_id uuid, category_id uuid, department_id uuid,
                                                  brand_id uuid, season_id uuid, gender_id uuid, color_id uuid, size_group_id uuid, product_type_id uuid,
                                                  qty numeric, list_price bigint, unit_price bigint, discount_source text, rule_id uuid,
                                                  conflict_group_id uuid, discount_amount bigint, net_amount bigint, unit_cost numeric, cost_amount bigint)
     ORDER BY r.line_no;
    IF jsonb_typeof(p_payments) = 'array' THEN
        INSERT INTO sales.payments (company_id, invoice_id, store_id, sale_date, method, payment_account_id, amount, reference)
        SELECT p_company, v_invoice, p_store, p_sale_date, x.elem ->> 'method', (x.elem ->> 'paymentAccountId')::uuid,
               (x.elem ->> 'amount')::bigint, NULLIF(btrim(x.elem ->> 'reference'), '')
          FROM jsonb_array_elements(p_payments) AS x(elem);
    END IF;
    IF NULLIF(btrim(p_description), '') IS NOT NULL OR p_replaces_invoice IS NOT NULL THEN
        INSERT INTO sales.invoice_extras (company_id, invoice_id, store_id, description, replaces_invoice_id)
        VALUES (p_company, v_invoice, p_store, NULLIF(btrim(p_description), ''), p_replaces_invoice);
    END IF;
    RETURN v_invoice;
END $function$;

REVOKE ALL ON FUNCTION sales.post_sale_invoice(uuid,uuid,date,uuid,uuid,uuid,text,text,uuid,text,jsonb,jsonb,core.money,text,text,uuid,text,boolean) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION sales.post_sale_invoice(uuid,uuid,date,uuid,uuid,uuid,text,text,uuid,text,jsonb,jsonb,core.money,text,text,uuid,text,boolean) TO pos_app;

CREATE OR REPLACE FUNCTION sales.post_exchange(p_company uuid, p_store uuid, p_date date, p_client_transaction uuid, p_customer uuid, p_salesman uuid, p_walkin_name text, p_walkin_mobile text, p_device uuid, p_description text, p_return_lines jsonb, p_sale_lines jsonb, p_payments jsonb, p_change core.money)
 RETURNS TABLE(return_invoice_id uuid, sale_invoice_id uuid)
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_walkin   uuid;
    v_customer uuid;
    v_return   uuid;
    v_sale     uuid;
    v_return_net bigint;
    v_sale_credit bigint;
BEGIN
    SELECT id INTO v_walkin FROM contacts.customers WHERE company_id = p_company AND code = 'WALKIN' AND NOT is_deleted;
    v_customer := p_customer;
    IF v_customer IS NULL THEN
        IF v_walkin IS NULL THEN
            RAISE EXCEPTION 'the Cash Sale customer of this company is missing: choose a customer for the exchange' USING ERRCODE = 'check_violation';
        END IF;
        v_customer := v_walkin;
    END IF;
    v_return := sales.post_return_invoice(p_company, p_store, p_date, md5(p_client_transaction::text || ':return')::uuid, v_customer,
                                          p_description, p_return_lines, p_device, p_customer IS NULL);
    v_sale := sales.post_sale_invoice(p_company, p_store, p_date, p_client_transaction, v_customer, p_salesman, p_walkin_name, p_walkin_mobile, p_device,
                                      p_description, p_sale_lines, p_payments, p_change,
                                      'INVOICE.EXCHANGE_INVOICE.CHANGE_SELLING_PRICE', 'INVOICE.EXCHANGE_INVOICE.GIVE_DISCOUNT',
                                      NULL, NULL, p_customer IS NULL);
    UPDATE sales.invoices SET related_invoice_id = v_sale   WHERE company_id = p_company AND id = v_return AND related_invoice_id IS NULL;
    UPDATE sales.invoices SET related_invoice_id = v_return WHERE company_id = p_company AND id = v_sale   AND related_invoice_id IS NULL;
    IF p_customer IS NULL THEN
        SELECT -net_amount INTO v_return_net FROM sales.invoices WHERE company_id = p_company AND id = v_return;
        SELECT credit_amount INTO v_sale_credit FROM sales.invoices WHERE company_id = p_company AND id = v_sale;
        IF v_sale_credit <> v_return_net THEN
            RAISE EXCEPTION 'With the Cash Sale customer the difference must be paid in full: the new items must cost at least as much as the returned items (%) and the payment must equal the difference. Choose a customer to keep a balance.', v_return_net
                USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    RETURN QUERY SELECT v_return, v_sale;
END $function$;

CREATE OR REPLACE FUNCTION rpt.customer_balances(p_company uuid)
 RETURNS TABLE(out_customer_id uuid, out_customer text, out_balance core.money, out_last_entry date)
 LANGUAGE plpgsql
 STABLE
AS $function$
BEGIN
    PERFORM sec.require_permission(p_company, core.current_user_id(), 'REPORT_VIEW');
    RETURN QUERY
    SELECT b.customer_id, p.name, b.balance::core.money, b.last_entry_date
      FROM contacts.customer_balances b
      JOIN contacts.customers p ON p.company_id = b.company_id AND p.id = b.customer_id
     WHERE b.company_id = p_company AND b.balance <> 0
     ORDER BY p.name;
END $function$;

GRANT EXECUTE ON FUNCTION rpt.customer_balances(uuid) TO pos_app;

CREATE OR REPLACE VIEW contacts.v_contact_directory WITH (security_invoker = true) AS
 SELECT customers.company_id,
    'CUSTOMER'::text AS kind_code,
    customers.id,
    customers.code,
    customers.name,
    customers.phone,
    customers.status,
    customers.is_deleted
   FROM contacts.customers
UNION ALL
 SELECT vendors.company_id,
    'VENDOR'::text AS kind_code,
    vendors.id,
    vendors.code,
    vendors.name,
    vendors.phone,
    vendors.status,
    vendors.is_deleted
   FROM contacts.vendors
UNION ALL
 SELECT staff.company_id,
    'STAFF'::text AS kind_code,
    staff.id,
    staff.code,
    staff.name,
    staff.phone,
    staff.status,
    staff.is_deleted
   FROM contacts.staff;

DROP INDEX contacts.ux_customers_walk_in;
ALTER TABLE contacts.customers DROP COLUMN is_walk_in;
