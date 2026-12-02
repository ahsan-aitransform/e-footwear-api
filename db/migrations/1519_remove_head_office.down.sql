-- Down of 1519: the head office store comes back and takes the company-level rows (store NULL), the keys, defaults, policy and functions are the ones
-- from before 1519. The checks that kept the head office out of stock, sales and transfers are not restored (they only guarded against it).

ALTER TABLE core.stores ADD COLUMN is_head_office boolean NOT NULL DEFAULT false;
DROP TRIGGER trg_store_created ON core.stores;
CREATE TRIGGER trg_store_created AFTER INSERT ON core.stores FOR EACH ROW WHEN (new.id <> '00000000-0000-0000-0000-000000000000'::uuid) EXECUTE FUNCTION core.on_store_created();

-- the functions as they were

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
    IF p_contact_kind = 'CUSTOMER' AND (p_debit > 0 OR p_credit > 0) THEN
        RAISE EXCEPTION 'customers get no credit, so they have no opening balance' USING ERRCODE = 'check_violation';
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

CREATE OR REPLACE FUNCTION acct.post_voucher(p_company uuid, p_store uuid, p_type text, p_date date, p_debit_account uuid, p_debit_contact_kind text, p_debit_contact_id uuid, p_credit_account uuid, p_credit_contact_kind text, p_credit_contact_id uuid, p_amount core.money, p_payment_mode text, p_ref_no text, p_description text, p_client_transaction uuid, p_allocations jsonb DEFAULT NULL::jsonb)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_existing      uuid;
    v_debit         uuid;
    v_credit        uuid;
    v_voucher       uuid := uuidv7();
    v_entry         uuid;
    v_number        bigint;
    v_date          date;
    v_line          int := 1;
    v_narration     text;
    v_item          jsonb;
    v_invoice       uuid;
    v_alloc         bigint;
    v_alloc_total   bigint := 0;
    v_remaining     bigint;
BEGIN
    PERFORM sec.require_permission(p_company, core.current_user_id(), 'VOUCHER_POST');
    IF p_type IS NULL OR p_type NOT IN ('PAYMENT', 'RECEIPT', 'EXPENSE', 'JOURNAL') THEN
        RAISE EXCEPTION 'voucher type % is not valid', p_type USING ERRCODE = 'check_violation';
    END IF;
    IF p_amount IS NULL OR p_amount <= 0 THEN
        RAISE EXCEPTION 'the voucher amount must be more than zero' USING ERRCODE = 'check_violation';
    END IF;
    IF p_client_transaction IS NOT NULL THEN
        SELECT v.id INTO v_existing FROM acct.vouchers v
         WHERE v.company_id = p_company AND v.client_transaction_id = p_client_transaction;
        IF FOUND THEN RETURN v_existing; END IF;
    END IF;
    PERFORM 1 FROM core.stores s WHERE s.company_id = p_company AND s.id = p_store AND s.is_active;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'store % was not found or is not active', p_store USING ERRCODE = 'check_violation';
    END IF;
    IF NOT core.store_allowed(p_store) THEN
        RAISE EXCEPTION 'you do not have access to store %', p_store USING ERRCODE = 'insufficient_privilege';
    END IF;
    v_debit  := acct.resolve_voucher_side(p_company, p_debit_account, p_debit_contact_kind, p_debit_contact_id, 'debit');
    v_credit := acct.resolve_voucher_side(p_company, p_credit_account, p_credit_contact_kind, p_credit_contact_id, 'credit');
    IF v_debit = v_credit THEN
        RAISE EXCEPTION 'debit and credit must be different (two contacts cannot be posted against each other: use an account in between)'
            USING ERRCODE = 'check_violation';
    END IF;
    v_date := COALESCE(p_date, CURRENT_DATE);
    v_number := core.next_number(p_company, p_store, p_type || '_VOUCHER');
    v_narration := initcap(lower(p_type)) || ' voucher ' || v_number
                   || COALESCE(': ' || NULLIF(btrim(p_description), ''), '');
    INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
    VALUES (p_company, v_date, p_store, 'VOUCHER', v_voucher, v_narration, core.current_user_id())
    RETURNING id INTO v_entry;
    v_line := acct.add_line(p_company, v_entry, v_date, v_line, p_store, v_debit, p_debit_contact_kind, p_debit_contact_id, p_amount, 0, p_description);
    v_line := acct.add_line(p_company, v_entry, v_date, v_line, p_store, v_credit, p_credit_contact_kind, p_credit_contact_id, 0, p_amount, p_description);
    INSERT INTO acct.vouchers (company_id, id, store_id, voucher_type, voucher_no, voucher_date, debit_account_id, credit_account_id,
                               amount, customer_id, vendor_id, staff_id, payment_mode, ref_no, description, journal_entry_id, client_transaction_id, created_by)
    VALUES (p_company, v_voucher, p_store, p_type, v_number, v_date, v_debit, v_credit,
            p_amount,
            CASE WHEN COALESCE(p_debit_contact_kind, p_credit_contact_kind) = 'CUSTOMER' THEN COALESCE(p_debit_contact_id, p_credit_contact_id) END,
            CASE WHEN COALESCE(p_debit_contact_kind, p_credit_contact_kind) = 'VENDOR' THEN COALESCE(p_debit_contact_id, p_credit_contact_id) END,
            CASE WHEN COALESCE(p_debit_contact_kind, p_credit_contact_kind) = 'STAFF' THEN COALESCE(p_debit_contact_id, p_credit_contact_id) END,
            p_payment_mode, NULLIF(btrim(p_ref_no), ''),
            NULLIF(btrim(p_description), ''), v_entry, p_client_transaction, core.current_user_id());
    IF p_allocations IS NOT NULL AND jsonb_typeof(p_allocations) = 'array' AND jsonb_array_length(p_allocations) > 0 THEN
        IF NOT ((p_type = 'PAYMENT' AND p_debit_contact_kind = 'VENDOR' AND p_debit_contact_id IS NOT NULL) OR (p_type = 'RECEIPT' AND p_credit_contact_kind = 'CUSTOMER' AND p_credit_contact_id IS NOT NULL)) THEN
            RAISE EXCEPTION 'allocations apply only to a payment to a vendor or a receipt from a customer' USING ERRCODE = 'check_violation';
        END IF;
        FOR v_item IN SELECT * FROM jsonb_array_elements(p_allocations) LOOP
            v_invoice := (v_item ->> 'invoiceId')::uuid;
            v_alloc   := (v_item ->> 'amount')::bigint;
            IF v_invoice IS NULL OR v_alloc IS NULL OR v_alloc <= 0 THEN
                RAISE EXCEPTION 'every allocation needs an invoice and an amount above zero' USING ERRCODE = 'check_violation';
            END IF;
            IF p_type = 'PAYMENT' THEN
                PERFORM 1 FROM purch.invoices i
                 WHERE i.company_id = p_company AND i.id = v_invoice FOR UPDATE;
                SELECT b.remaining_amount INTO v_remaining FROM purch.v_invoice_balance b
                 WHERE b.company_id = p_company AND b.invoice_id = v_invoice AND b.vendor_id = p_debit_contact_id;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'purchase invoice % is not an open invoice of this vendor', v_invoice USING ERRCODE = 'check_violation';
                END IF;
                IF v_alloc > v_remaining THEN
                    RAISE EXCEPTION 'allocation % is more than the remaining % of purchase invoice %', v_alloc, v_remaining, v_invoice
                        USING ERRCODE = 'check_violation';
                END IF;
                INSERT INTO acct.voucher_allocations (company_id, voucher_id, store_id, purchase_invoice_id, amount)
                VALUES (p_company, v_voucher, p_store, v_invoice, v_alloc);
            ELSE
                PERFORM 1 FROM sales.invoices i
                 WHERE i.company_id = p_company AND i.id = v_invoice FOR UPDATE;
                SELECT i.credit_amount - COALESCE((SELECT SUM(va.amount)
                                                     FROM acct.voucher_allocations va
                                                     JOIN acct.vouchers v ON v.company_id = va.company_id AND v.id = va.voucher_id AND v.status = 'POSTED'
                                                    WHERE va.company_id = i.company_id AND va.sale_invoice_id = i.id), 0)
                  INTO v_remaining
                  FROM sales.invoices i
                 WHERE i.company_id = p_company AND i.id = v_invoice AND i.doc_type = 'SALE' AND i.status = 'POSTED'
                   AND i.customer_id = p_credit_contact_id;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'sale invoice % is not a credit sale of this customer', v_invoice USING ERRCODE = 'check_violation';
                END IF;
                IF v_alloc > v_remaining THEN
                    RAISE EXCEPTION 'allocation % is more than the remaining % of sale invoice %', v_alloc, v_remaining, v_invoice
                        USING ERRCODE = 'check_violation';
                END IF;
                INSERT INTO acct.voucher_allocations (company_id, voucher_id, store_id, sale_invoice_id, amount)
                VALUES (p_company, v_voucher, p_store, v_invoice, v_alloc);
            END IF;
            v_alloc_total := v_alloc_total + v_alloc;
        END LOOP;
        IF v_alloc_total > p_amount THEN
            RAISE EXCEPTION 'the allocations total % but the voucher is only %', v_alloc_total, p_amount USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    RETURN v_voucher;
EXCEPTION
    WHEN unique_violation THEN
        -- A concurrent request with the same client transaction id won the race: return its voucher.
        IF p_client_transaction IS NOT NULL THEN
            SELECT v.id INTO v_existing FROM acct.vouchers v
             WHERE v.company_id = p_company AND v.client_transaction_id = p_client_transaction;
            IF FOUND THEN RETURN v_existing; END IF;
        END IF;
        RAISE;
END $function$;

CREATE OR REPLACE FUNCTION acct.role_account(p_company uuid, p_role text)
 RETURNS uuid
 LANGUAGE plpgsql
 STABLE
AS $function$
DECLARE v_id uuid;
BEGIN
    SELECT id INTO v_id FROM acct.accounts
     WHERE company_id = p_company AND system_role = p_role AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND is_active;
    IF v_id IS NULL THEN
        RAISE EXCEPTION 'account role % is not configured for company %', p_role, p_company
            USING ERRCODE = 'check_violation';
    END IF;
    RETURN v_id;
END $function$;

CREATE OR REPLACE FUNCTION acct.seed_default_chart(p_company uuid)
 RETURNS void
 LANGUAGE plpgsql
AS $function$
BEGIN
    INSERT INTO acct.account_groups (company_id, group_code, main_type, name)
    SELECT p_company, g.group_code, g.main_type, acct.default_group_name(g.group_code)
      FROM (VALUES ('101','ASSET'), ('102','ASSET'), ('103','ASSET'),
                   ('201','LIABILITY'), ('202','LIABILITY'), ('203','LIABILITY'), ('209','LIABILITY'),
                   ('301','CAPITAL'), ('302','CAPITAL'),
                   ('401','INCOME'),
                   ('501','STOCK'), ('502','STOCK'),
                   ('600','EXPENSE'), ('601','EXPENSE'), ('602','EXPENSE'), ('603','EXPENSE'), ('610','EXPENSE'))
           AS g(group_code, main_type);
    INSERT INTO acct.accounts (company_id, code, main_type, group_code, name, store_id, system_role, is_subledger_control) VALUES
        (p_company, '1010', 'ASSET',     '101', 'Cash in hand (head office)', '00000000-0000-0000-0000-000000000000'::uuid, 'CASH', false),
        (p_company, '1020', 'ASSET',     '102', 'Bank',                       '00000000-0000-0000-0000-000000000000'::uuid, 'BANK', false),
        (p_company, '1030', 'ASSET',     '103', 'Subledger control (customers, vendors, staff)', '00000000-0000-0000-0000-000000000000'::uuid, 'SUBLEDGER_CONTROL', true),
        (p_company, '2010', 'LIABILITY', '201', 'Tax payable',                '00000000-0000-0000-0000-000000000000'::uuid, 'TAX_PAYABLE', false),
        (p_company, '2020', 'LIABILITY', '202', 'Salary payable',             '00000000-0000-0000-0000-000000000000'::uuid, 'SALARY_PAYABLE', false),
        (p_company, '2030', 'LIABILITY', '203', 'Expense payable',            '00000000-0000-0000-0000-000000000000'::uuid, 'EXPENSE_PAYABLE', false),
        (p_company, '3010', 'CAPITAL',   '301', 'Capital / investment',       '00000000-0000-0000-0000-000000000000'::uuid, 'CAPITAL', false),
        (p_company, '3020', 'CAPITAL',   '302', 'Opening balance equity',     '00000000-0000-0000-0000-000000000000'::uuid, 'OPENING_EQUITY', false),
        (p_company, '5010', 'STOCK',     '501', 'Stock in transit',           '00000000-0000-0000-0000-000000000000'::uuid, 'TRANSIT', false),
        (p_company, '6010', 'EXPENSE',   '601', 'Stock loss (company bearer)', '00000000-0000-0000-0000-000000000000'::uuid, 'STOCK_LOSS', false);
    INSERT INTO acct.accounts (company_id, code, main_type, group_code, name, store_id, system_role)
    SELECT p_company, 'EXP-' || c.code, 'EXPENSE', '610', 'Expense: ' || c.name, '00000000-0000-0000-0000-000000000000'::uuid, NULL
      FROM (VALUES ('RENT','Rent'), ('UTILITY','Utility bills'), ('RENOVATION','Renovation'),
                   ('BILTY','Bilty (freight / transport)'), ('MISC','Miscellaneous')) AS c(code, name);
    INSERT INTO acct.accounts (company_id, code, main_type, group_code, name, store_id, system_role) VALUES
        (p_company, '4010', 'INCOME',    '401', 'Sales',                        '00000000-0000-0000-0000-000000000000'::uuid, 'SALES'),
        (p_company, '5020', 'STOCK',     '502', 'Stock on hand',                '00000000-0000-0000-0000-000000000000'::uuid, 'STOCK'),
        (p_company, '6100', 'EXPENSE',   '600', 'Cost of goods sold',           '00000000-0000-0000-0000-000000000000'::uuid, 'COGS'),
        (p_company, '2900', 'LIABILITY', '209', 'Suspense (to be cleared)',     '00000000-0000-0000-0000-000000000000'::uuid, 'SUSPENSE');
    INSERT INTO exp.expense_categories (company_id, code, name, gl_account_id, is_recurring)
    SELECT p_company, c.code, c.name, a.id, c.recurring
      FROM (VALUES ('RENT','Rent', true), ('UTILITY','Utility bills', true), ('RENOVATION','Renovation', false),
                   ('BILTY','Bilty (freight / transport)', false), ('MISC','Miscellaneous', false))
           AS c(code, name, recurring)
      JOIN acct.accounts a ON a.company_id = p_company AND a.code = 'EXP-' || c.code;
END $function$;

CREATE OR REPLACE FUNCTION catalog.allocate_next_product_code()
 RETURNS text
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'pg_catalog', 'public'
AS $function$
DECLARE
    v_company    uuid := core.current_company_id();
    v_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_all_stores text := current_setting('app.all_stores', true);
    v_code       text;
BEGIN
    IF v_company IS NULL THEN
        RAISE EXCEPTION 'the session has no company' USING ERRCODE = 'insufficient_privilege';
    END IF;
    -- The head-office series is company-wide; row-level security would hide it from a store-restricted user, so the setting is
    -- widened for this call only and put back before returning (it is transaction-local either way).
    PERFORM set_config('app.all_stores', 'on', true);
    LOOP
        v_code := core.next_number(v_company, v_head_office, 'PRODUCT_CODE')::text;
        EXIT WHEN NOT EXISTS (SELECT 1 FROM catalog.products p WHERE p.company_id = v_company AND p.code = v_code AND NOT p.is_deleted);
    END LOOP;
    PERFORM set_config('app.all_stores', COALESCE(v_all_stores, ''), true);
    RETURN v_code;
END $function$;

CREATE OR REPLACE FUNCTION catalog.peek_next_product_code()
 RETURNS text
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'pg_catalog', 'public'
AS $function$
DECLARE
    v_company     uuid := core.current_company_id();
    v_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_value       bigint;
BEGIN
    IF v_company IS NULL THEN
        RAISE EXCEPTION 'the session has no company' USING ERRCODE = 'insufficient_privilege';
    END IF;
    SELECT next_value INTO v_value FROM core.number_series
     WHERE company_id = v_company AND store_id = v_head_office AND series_code = 'PRODUCT_CODE' AND period_key = DATE '1900-01-01';
    v_value := COALESCE(v_value, 1);
    WHILE EXISTS (SELECT 1 FROM catalog.products p WHERE p.company_id = v_company AND p.code = v_value::text AND NOT p.is_deleted) LOOP
        v_value := v_value + 1;
    END LOOP;
    RETURN v_value::text;
END $function$;

CREATE OR REPLACE FUNCTION core.enforce_store_limit()
 RETURNS trigger
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'pg_catalog', 'public'
AS $function$
DECLARE
    v_limit int;
    v_count int;
BEGIN
    IF NEW.is_head_office OR NOT NEW.is_active THEN RETURN NEW; END IF;
    SELECT p.max_stores INTO v_limit
      FROM platform.companies c JOIN platform.plans p ON p.code = c.plan_code WHERE c.id = NEW.company_id;
    SELECT count(*) INTO v_count FROM core.stores s
     WHERE s.company_id = NEW.company_id AND NOT s.is_head_office AND s.is_active
       AND (TG_OP = 'INSERT' OR s.id <> NEW.id);
    IF v_limit IS NOT NULL AND v_count >= v_limit THEN
        RAISE EXCEPTION 'the plan allows at most % active stores', v_limit USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END $function$;

CREATE OR REPLACE FUNCTION core.store_allowed(p_store uuid)
 RETURNS boolean
 LANGUAGE sql
 STABLE
AS $function$ SELECT COALESCE(current_setting('app.all_stores', true), 'off') = 'on'
       OR p_store = ANY (COALESCE(string_to_array(NULLIF(current_setting('app.store_ids', true), ''), ',')::uuid[],
                                  '{}'::uuid[])) $function$;

CREATE OR REPLACE FUNCTION exp.approve_expense(p_company uuid, p_expense uuid, p_user uuid)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    e         exp.expenses%ROWTYPE;
    v_gl      uuid;
    v_payable uuid;
    v_entry   uuid;
    v_next    int;
BEGIN
    PERFORM sec.require_permission(p_company, p_user, 'EXPENSE_APPROVE');
    SELECT * INTO e FROM exp.expenses WHERE company_id = p_company AND id = p_expense FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'expense % not found', p_expense; END IF;
    IF e.status <> 'SUBMITTED' THEN
        RAISE EXCEPTION 'expense % is %, only a SUBMITTED expense can be approved', e.id, e.status
            USING ERRCODE = 'check_violation';
    END IF;
    IF e.submitted_by = p_user THEN
        RAISE EXCEPTION 'the person who submitted expense % cannot approve it', e.id USING ERRCODE = 'check_violation';
    END IF;
    SELECT gl_account_id INTO v_gl FROM exp.expense_categories WHERE company_id = p_company AND id = e.category_id;
    SELECT id INTO v_payable FROM acct.accounts WHERE company_id = p_company AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND system_role = 'EXPENSE_PAYABLE';

    INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
    VALUES (p_company, e.expense_date, e.store_id, 'EXPENSE', e.id, 'Expense ' || e.id || ' approved', p_user)
    RETURNING id INTO v_entry;

    INSERT INTO acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, debit, credit)
    SELECT p_company, v_entry, e.expense_date, ROW_NUMBER() OVER (ORDER BY x.store_id), x.store_id, v_gl, x.amount, 0
      FROM (
        SELECT a.store_id, a.amount FROM exp.expense_allocations a
         WHERE a.company_id = p_company AND a.expense_id = e.id
        UNION ALL
        SELECT e.store_id, e.amount
         WHERE NOT EXISTS (SELECT 1 FROM exp.expense_allocations a
                            WHERE a.company_id = p_company AND a.expense_id = e.id)
      ) x;

    SELECT COUNT(*) + 1 INTO v_next FROM acct.journal_lines
     WHERE company_id = p_company AND entry_id = v_entry AND entry_date = e.expense_date;
    INSERT INTO acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, debit, credit)
    VALUES (p_company, v_entry, e.expense_date, v_next, '00000000-0000-0000-0000-000000000000'::uuid, v_payable, 0, e.amount);

    UPDATE exp.expenses SET status = 'POSTED', approved_by = p_user, approved_at = now(), journal_entry_id = v_entry
     WHERE company_id = p_company AND id = p_expense;
    RETURN v_entry;
END $function$;

CREATE OR REPLACE FUNCTION exp.check_allocation_allowed()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
DECLARE
    e exp.expenses%ROWTYPE;
BEGIN
    SELECT * INTO e FROM exp.expenses WHERE company_id = NEW.company_id AND id = NEW.expense_id;
    IF e.store_id <> '00000000-0000-0000-0000-000000000000'::uuid THEN
        RAISE EXCEPTION 'only head-office expenses (store 0) can be allocated to stores' USING ERRCODE = 'check_violation';
    END IF;
    IF e.status NOT IN ('DRAFT','SUBMITTED') THEN
        RAISE EXCEPTION 'expense % is %, allocations can change only before approval', e.id, e.status
            USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END $function$;

CREATE OR REPLACE FUNCTION hr.approve_payroll_run(p_company uuid, p_run uuid, p_user uuid)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_run   hr.payroll_runs%ROWTYPE;
    v_total numeric;
    v_exp   uuid;
    v_pay   uuid;
    v_entry uuid;
BEGIN
    PERFORM sec.require_permission(p_company, p_user, 'PAYROLL_APPROVE');
    SELECT * INTO v_run FROM hr.payroll_runs WHERE company_id = p_company AND id = p_run FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'payroll run % not found', p_run; END IF;
    IF v_run.status <> 'DRAFT' THEN
        RAISE EXCEPTION 'payroll run % is %, only a DRAFT can be approved', p_run, v_run.status USING ERRCODE = 'check_violation';
    END IF;
    SELECT COALESCE(SUM(net_pay), 0) INTO v_total FROM hr.payroll_lines
     WHERE company_id = p_company AND payroll_run_id = p_run AND status = 'DRAFT';
    SELECT id INTO v_exp FROM acct.accounts WHERE company_id = p_company AND store_id = v_run.store_id AND system_role = 'SALARY_EXPENSE';
    SELECT id INTO v_pay FROM acct.accounts WHERE company_id = p_company AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND system_role = 'SALARY_PAYABLE';

    INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
    VALUES (p_company, v_run.period_month, v_run.store_id, 'PAYROLL', p_run,
            'Salary ' || to_char(v_run.period_month, 'YYYY-MM'), p_user)
    RETURNING id INTO v_entry;
    IF v_total <> 0 THEN
        INSERT INTO acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, debit, credit)
        VALUES (p_company, v_entry, v_run.period_month, 1, v_run.store_id, v_exp, core.round_money(p_company, v_total), 0),
               (p_company, v_entry, v_run.period_month, 2, '00000000-0000-0000-0000-000000000000'::uuid, v_pay, 0, core.round_money(p_company, v_total));
    END IF;

    UPDATE hr.payroll_lines SET status = 'APPROVED'
     WHERE company_id = p_company AND payroll_run_id = p_run AND status = 'DRAFT';
    UPDATE hr.payroll_runs SET status = 'APPROVED', approved_by = p_user, approved_at = now(), journal_entry_id = v_entry
     WHERE company_id = p_company AND id = p_run;
    RETURN v_entry;
END $function$;

CREATE OR REPLACE FUNCTION hr.pay_salary(p_company uuid, p_line uuid, p_amount numeric, p_method text, p_paid_on date, p_user uuid, p_reference text DEFAULT NULL::text)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    l       hr.payroll_lines%ROWTYPE;
    v_cash  uuid;
    v_pay   uuid;
    v_entry uuid;
    v_id    uuid;
BEGIN
    PERFORM sec.require_permission(p_company, p_user, 'PAYROLL_APPROVE');
    SELECT * INTO l FROM hr.payroll_lines WHERE company_id = p_company AND id = p_line;
    IF NOT FOUND THEN RAISE EXCEPTION 'payroll line % not found', p_line; END IF;
    IF p_method = 'CASH' THEN
        SELECT id INTO v_cash FROM acct.accounts WHERE company_id = p_company AND store_id = l.store_id AND system_role = 'CASH';
    ELSE
        SELECT id INTO v_cash FROM acct.accounts WHERE company_id = p_company AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND system_role = 'BANK';
    END IF;
    SELECT id INTO v_pay FROM acct.accounts WHERE company_id = p_company AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND system_role = 'SALARY_PAYABLE';
    INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, description, posted_by)
    VALUES (p_company, p_paid_on, l.store_id, 'SALARY_PAYMENT', 'Salary paid to employee ' || l.staff_id, p_user)
    RETURNING id INTO v_entry;
    INSERT INTO acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, staff_id, debit, credit)
    VALUES (p_company, v_entry, p_paid_on, 1, '00000000-0000-0000-0000-000000000000'::uuid, v_pay, l.staff_id, core.round_money(p_company, p_amount), 0),
           (p_company, v_entry, p_paid_on, 2, l.store_id, v_cash, NULL, 0, core.round_money(p_company, p_amount));
    INSERT INTO hr.salary_payments (company_id, store_id, payroll_line_id, staff_id, paid_on, amount,
        method, reference, journal_entry_id, paid_by)
    VALUES (p_company, l.store_id, p_line, l.staff_id, p_paid_on, core.round_money(p_company, p_amount),
        p_method, p_reference, v_entry, p_user)
    RETURNING id INTO v_id;
    RETURN v_id;
END $function$;

CREATE OR REPLACE FUNCTION inv.close_transfer(p_company uuid, p_transfer uuid, p_user uuid)
 RETURNS void
 LANGUAGE plpgsql
AS $function$
DECLARE
    t          inv.transfers%ROWTYPE;
    r          record;
    v_date     date;
    v_entry    uuid;
    v_transit  uuid;
    v_stock    uuid;
    v_value    numeric := 0;
    v_missing  boolean := false;
BEGIN
    PERFORM sec.require_permission(p_company, p_user, 'TRANSFER_RECEIVE');
    PERFORM set_config('app.internal_transfer_write', 'on', true);
    SELECT * INTO t FROM inv.transfers WHERE company_id = p_company AND id = p_transfer FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'transfer % not found', p_transfer; END IF;
    IF t.status NOT IN ('SHIPPED','RECEIVING') THEN
        RAISE EXCEPTION 'transfer % is %, only a SHIPPED or RECEIVING transfer can be closed', t.id, t.status
            USING ERRCODE = 'check_violation';
    END IF;
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_date FROM platform.companies c WHERE c.id = p_company;
    SELECT id INTO v_transit FROM acct.accounts WHERE company_id = p_company AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND system_role = 'TRANSIT';
    SELECT id INTO v_stock FROM acct.accounts WHERE company_id = p_company AND store_id = t.to_store_id AND system_role = 'STOCK';

    FOR r IN SELECT l.* FROM inv.transfer_lines l
              WHERE l.company_id = p_company AND l.transfer_id = p_transfer ORDER BY l.variant_id
    LOOP
        IF r.qty_received > 0 THEN
            PERFORM inv.post_stock_move(p_company, t.to_store_id, r.variant_id, r.qty_received,
                                        'TRANSFER_IN', t.id, r.unit_cost, v_date);
            v_value := v_value + r.qty_received * r.unit_cost;
        END IF;
        IF r.qty_shipped - r.qty_received > 0 THEN
            INSERT INTO inv.transfer_loss_cases (company_id, transfer_id, transfer_line_id, qty, reason, raised_by)
            VALUES (p_company, t.id, r.id, r.qty_shipped - r.qty_received, 'NOT_RECEIVED_AT_CLOSE', p_user);
            UPDATE inv.transfer_lines SET qty_missing = r.qty_shipped - r.qty_received
             WHERE company_id = p_company AND id = r.id;
            v_missing := true;
        END IF;
    END LOOP;

    IF v_value > 0 THEN
        INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
        VALUES (p_company, v_date, t.to_store_id, 'TRANSFER', t.id,
                'Transfer ' || t.transfer_no || ' received', p_user)
        RETURNING id INTO v_entry;
        INSERT INTO acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, debit, credit)
        VALUES (p_company, v_entry, v_date, 1, t.to_store_id, v_stock, core.round_money(p_company, v_value), 0),
               (p_company, v_entry, v_date, 2, '00000000-0000-0000-0000-000000000000'::uuid, v_transit, 0, core.round_money(p_company, v_value));
    END IF;

    UPDATE inv.transfers
       SET status = CASE WHEN v_missing THEN 'COMPLETED_WITH_MISSING' ELSE 'COMPLETED' END,
           closed_by = p_user, closed_at = now()
     WHERE company_id = p_company AND id = p_transfer;
    INSERT INTO inv.transfer_events (company_id, transfer_id, event_type, user_id)
    VALUES (p_company, p_transfer, 'COMPLETE', p_user);
END $function$;

CREATE OR REPLACE FUNCTION inv.create_stock_audit(p_company uuid, p_store uuid, p_date date, p_client_transaction uuid, p_note text)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    c_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_existing uuid;
    v_document uuid := uuidv7();
    v_today    date;
BEGIN
    PERFORM inv.ensure_permission(p_company, 'STOCK_AUDIT', 'You are not allowed to audit stock.');
    IF p_client_transaction IS NULL THEN
        RAISE EXCEPTION 'a client transaction id is required' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended('inv.client_transaction:' || p_client_transaction::text, 0));
    SELECT id INTO v_existing FROM inv.documents WHERE company_id = p_company AND document_uuid = p_client_transaction;
    IF v_existing IS NOT NULL THEN
        RETURN v_existing;
    END IF;
    IF p_store IS NULL OR p_store = c_head_office THEN
        RAISE EXCEPTION 'choose the store that is counted' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM 1 FROM core.stores WHERE company_id = p_company AND id = p_store AND is_active;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'the store was not found or is not active' USING ERRCODE = 'check_violation';
    END IF;
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_today FROM platform.companies c WHERE c.id = p_company;
    IF p_date IS NULL OR p_date > v_today THEN
        RAISE EXCEPTION 'the audit date cannot be in the future' USING ERRCODE = 'check_violation';
    END IF;
    INSERT INTO inv.documents (company_id, id, store_id, doc_type, doc_no, doc_date, status, reason, document_uuid, created_by)
    VALUES (p_company, v_document, p_store, 'AUDIT', core.next_number(p_company, p_store, 'STOCK_AUDIT'), p_date, 'DRAFT',
            NULLIF(btrim(p_note), ''), p_client_transaction, core.current_user_id());
    RETURN v_document;
END $function$;

CREATE OR REPLACE FUNCTION inv.create_transfer(p_company uuid, p_from uuid, p_to uuid, p_client_transaction uuid, p_note text)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    c_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_existing uuid;
    v_transfer uuid := uuidv7();
BEGIN
    PERFORM inv.ensure_permission(p_company, 'TRANSFER_CREATE', 'You are not allowed to create stock transfers.');
    IF p_client_transaction IS NULL THEN
        RAISE EXCEPTION 'a client transaction id is required' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended('inv.client_transaction:' || p_client_transaction::text, 0));
    SELECT id INTO v_existing FROM inv.transfers WHERE company_id = p_company AND document_uuid = p_client_transaction;
    IF v_existing IS NOT NULL THEN
        RETURN v_existing;
    END IF;
    IF p_from IS NULL OR p_to IS NULL OR p_from = c_head_office OR p_to = c_head_office THEN
        RAISE EXCEPTION 'choose the sending and the receiving store' USING ERRCODE = 'check_violation';
    END IF;
    IF p_from = p_to THEN
        RAISE EXCEPTION 'the sending and the receiving store must be different' USING ERRCODE = 'check_violation';
    END IF;
    IF (SELECT count(*) FROM core.stores WHERE company_id = p_company AND id IN (p_from, p_to) AND is_active) <> 2 THEN
        RAISE EXCEPTION 'both stores must be active stores of this company' USING ERRCODE = 'check_violation';
    END IF;
    INSERT INTO inv.transfers (company_id, id, transfer_no, from_store_id, to_store_id, status, note, document_uuid, created_by)
    VALUES (p_company, v_transfer, core.next_number(p_company, p_from, 'STOCK_TRANSFER'), p_from, p_to, 'DRAFT',
            NULLIF(btrim(p_note), ''), p_client_transaction, core.current_user_id());
    RETURN v_transfer;
END $function$;

CREATE OR REPLACE FUNCTION inv.decide_loss_case(p_company uuid, p_case uuid, p_decision text, p_bearer text, p_user uuid)
 RETURNS void
 LANGUAGE plpgsql
AS $function$
DECLARE
    c          inv.transfer_loss_cases%ROWTYPE;
    t          inv.transfers%ROWTYPE;
    l          inv.transfer_lines%ROWTYPE;
    v_date     date;
    v_transit  uuid;
    v_target   uuid;
    v_store    uuid;
    v_entry    uuid;
    v_value    numeric;
BEGIN
    PERFORM sec.require_permission(p_company, p_user, 'TRANSFER_LOSS_DECIDE');
    PERFORM set_config('app.internal_transfer_write', 'on', true);
    SELECT * INTO c FROM inv.transfer_loss_cases WHERE company_id = p_company AND id = p_case FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'loss case % not found', p_case; END IF;
    IF c.status <> 'OPEN' THEN
        RAISE EXCEPTION 'loss case % is %, only an OPEN case can be decided', c.id, c.status USING ERRCODE = 'check_violation';
    END IF;
    SELECT * INTO t FROM inv.transfers WHERE company_id = p_company AND id = c.transfer_id;
    SELECT * INTO l FROM inv.transfer_lines WHERE company_id = p_company AND id = c.transfer_line_id;
    SELECT (now() AT TIME ZONE tz.timezone)::date INTO v_date FROM platform.companies tz WHERE tz.id = p_company;
    SELECT id INTO v_transit FROM acct.accounts WHERE company_id = p_company AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND system_role = 'TRANSIT';
    v_value := core.round_money(p_company, c.qty * l.unit_cost);

    IF p_decision = 'FOUND' THEN
        PERFORM inv.post_stock_move(p_company, t.to_store_id, l.variant_id, c.qty, 'TRANSFER_FOUND', c.id, l.unit_cost, v_date);
        SELECT id INTO v_target FROM acct.accounts WHERE company_id = p_company AND store_id = t.to_store_id AND system_role = 'STOCK';
        v_store := t.to_store_id;
        UPDATE inv.transfer_loss_cases SET status = 'FOUND', decided_by = p_user, decided_at = now()
         WHERE company_id = p_company AND id = p_case;
        INSERT INTO inv.transfer_events (company_id, transfer_id, variant_id, event_type, qty, user_id)
        VALUES (p_company, t.id, l.variant_id, 'MISSING_FOUND', c.qty, p_user);
    ELSIF p_decision = 'CHARGE' THEN
        IF p_bearer NOT IN ('COMPANY','SENDER_STORE','RECEIVER_STORE') THEN
            RAISE EXCEPTION 'bearer % is not valid', p_bearer USING ERRCODE = 'check_violation';
        END IF;
        -- FIX: the company bearer is the head office, whose store id is the nil uuid (the baseline wrote the integer 0 here)
        v_store := CASE p_bearer WHEN 'COMPANY' THEN '00000000-0000-0000-0000-000000000000'::uuid WHEN 'SENDER_STORE' THEN t.from_store_id ELSE t.to_store_id END;
        SELECT id INTO v_target FROM acct.accounts WHERE company_id = p_company AND store_id = v_store AND system_role = 'STOCK_LOSS';
        UPDATE inv.transfer_loss_cases SET status = 'WRITTEN_OFF', bearer = p_bearer, decided_by = p_user, decided_at = now()
         WHERE company_id = p_company AND id = p_case;
        INSERT INTO inv.transfer_events (company_id, transfer_id, variant_id, event_type, qty, reason, user_id)
        VALUES (p_company, t.id, l.variant_id, 'LOSS_WRITTEN_OFF', c.qty, p_bearer, p_user);
    ELSE
        RAISE EXCEPTION 'decision % is not valid (use FOUND or CHARGE)', p_decision USING ERRCODE = 'check_violation';
    END IF;

    IF v_value > 0 THEN
        INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
        VALUES (p_company, v_date, v_store, 'LOSS', c.id, 'Transfer ' || t.transfer_no || ' missing pieces ' || p_decision, p_user)
        RETURNING id INTO v_entry;
        INSERT INTO acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, debit, credit)
        VALUES (p_company, v_entry, v_date, 1, v_store, v_target, v_value, 0),
               (p_company, v_entry, v_date, 2, '00000000-0000-0000-0000-000000000000'::uuid, v_transit, 0, v_value);
        UPDATE inv.transfer_loss_cases SET journal_entry_id = v_entry
         WHERE company_id = p_company AND id = p_case;
    END IF;
END $function$;

CREATE OR REPLACE FUNCTION inv.post_shopping_bag_move(p_company uuid, p_store uuid, p_type text, p_quantity integer, p_invoice uuid DEFAULT NULL::uuid, p_note text DEFAULT NULL::text, p_client_transaction uuid DEFAULT NULL::uuid)
 RETURNS integer
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_balance integer;
BEGIN
    IF p_store IS NULL OR p_store = '00000000-0000-0000-0000-000000000000'::uuid THEN
        RAISE EXCEPTION 'choose the store of the shopping bags' USING ERRCODE = 'check_violation';
    END IF;
    -- a repeated stock change (same client transaction id) answers with what the first one left
    IF p_client_transaction IS NOT NULL THEN
        PERFORM pg_advisory_xact_lock(hashtextextended('inv.shopping_bags:' || p_client_transaction::text, 0));
        SELECT balance_after INTO v_balance FROM inv.shopping_bag_movements
         WHERE company_id = p_company AND client_transaction_id = p_client_transaction;
        IF FOUND THEN
            RETURN v_balance;
        END IF;
    END IF;
    -- a repeated sale gets the invoice that already exists (created by an earlier transaction): its bags were settled then
    IF p_type = 'SALE' AND NOT EXISTS (SELECT 1 FROM sales.invoices WHERE company_id = p_company AND id = p_invoice AND created_at = now()) THEN
        RETURN COALESCE((SELECT quantity_on_hand FROM inv.shopping_bag_stock WHERE company_id = p_company AND store_id = p_store), 0);
    END IF;
    INSERT INTO inv.shopping_bag_stock (company_id, store_id) VALUES (p_company, p_store) ON CONFLICT DO NOTHING;
    UPDATE inv.shopping_bag_stock SET quantity_on_hand = quantity_on_hand + p_quantity, updated_at = now()
     WHERE company_id = p_company AND store_id = p_store AND quantity_on_hand + p_quantity >= 0
    RETURNING quantity_on_hand INTO v_balance;
    IF NOT FOUND THEN
        SELECT quantity_on_hand INTO v_balance FROM inv.shopping_bag_stock WHERE company_id = p_company AND store_id = p_store;
        RAISE EXCEPTION 'Not enough shopping bags: % in stock, % needed.', v_balance, -p_quantity USING ERRCODE = 'check_violation';
    END IF;
    INSERT INTO inv.shopping_bag_movements (company_id, store_id, movement_type, quantity, balance_after, invoice_id, note, client_transaction_id)
    VALUES (p_company, p_store, p_type, p_quantity, v_balance, p_invoice, NULLIF(btrim(p_note), ''), p_client_transaction);
    RETURN v_balance;
END $function$;

CREATE OR REPLACE FUNCTION inv.post_stock_adjustment(p_company uuid, p_store uuid, p_date date, p_client_transaction uuid, p_description text, p_lines jsonb, p_kind text DEFAULT 'MANUAL'::text)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    c_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_existing  uuid;
    v_document  uuid := uuidv7();
    v_doc_no    bigint;
    v_today     date;
    v_count     int;
    v_value     numeric;
BEGIN
    PERFORM inv.ensure_permission(p_company, 'STOCK_ADJUST', 'You are not allowed to adjust stock.');
    IF p_client_transaction IS NULL THEN
        RAISE EXCEPTION 'a client transaction id is required' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended('inv.client_transaction:' || p_client_transaction::text, 0));
    SELECT id INTO v_existing FROM inv.documents WHERE company_id = p_company AND document_uuid = p_client_transaction;
    IF v_existing IS NOT NULL THEN
        RETURN v_existing;
    END IF;

    IF p_kind NOT IN ('MANUAL', 'COUNT_UPDATE') THEN
        RAISE EXCEPTION 'unknown adjustment kind %', p_kind USING ERRCODE = 'check_violation';
    END IF;
    IF p_store IS NULL OR p_store = c_head_office THEN
        RAISE EXCEPTION 'choose the store whose stock is adjusted' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM 1 FROM core.stores WHERE company_id = p_company AND id = p_store AND is_active;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'the store was not found or is not active' USING ERRCODE = 'check_violation';
    END IF;
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_today FROM platform.companies c WHERE c.id = p_company;
    IF p_date IS NULL OR p_date > v_today THEN
        RAISE EXCEPTION 'the adjustment date cannot be in the future' USING ERRCODE = 'check_violation';
    END IF;
    IF p_lines IS NULL OR jsonb_typeof(p_lines) <> 'array' OR jsonb_array_length(p_lines) < 1 THEN
        RAISE EXCEPTION 'add at least one item to the adjustment' USING ERRCODE = 'check_violation';
    END IF;
    v_count := jsonb_array_length(p_lines);
    IF v_count > 500 THEN
        RAISE EXCEPTION 'an adjustment can have at most 500 lines' USING ERRCODE = 'check_violation';
    END IF;
    IF (SELECT count(DISTINCT e->>'variantId') FROM jsonb_array_elements(p_lines) e) <> v_count THEN
        RAISE EXCEPTION 'each size can appear only once in an adjustment' USING ERRCODE = 'check_violation';
    END IF;

    v_doc_no := core.next_number(p_company, p_store, 'STOCK_ADJUSTMENT');
    INSERT INTO inv.documents (company_id, id, store_id, doc_type, doc_no, doc_date, status, reason, document_uuid, posted_at, posted_by, created_by)
    VALUES (p_company, v_document, p_store, 'ADJUSTMENT', v_doc_no, p_date, 'POSTED', NULLIF(btrim(p_description), ''), p_client_transaction,
            now(), core.current_user_id(), core.current_user_id());
    INSERT INTO inv.document_extras (company_id, document_id, store_id, kind) VALUES (p_company, v_document, p_store, p_kind);

    v_value := inv.apply_document_lines(p_company, p_store, v_document, p_date, 'ADJUSTMENT', p_lines);
    PERFORM inv.post_stock_variance_journal(p_company, p_store, p_date, 'STOCK_ADJUSTMENT', v_document,
                                            'Stock adjustment ' || v_doc_no, v_value);
    RETURN v_document;
END $function$;

CREATE OR REPLACE FUNCTION inv.request_claim(p_company uuid, p_store uuid, p_date date, p_client_transaction uuid, p_variant uuid, p_qty numeric, p_reason text, p_note text)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    c_head_office constant uuid := '00000000-0000-0000-0000-000000000000';
    v_existing uuid;
    v_claim    uuid := uuidv7();
    v_today    date;
BEGIN
    PERFORM inv.ensure_permission(p_company, 'CLAIM_REQUEST', 'You are not allowed to raise product claims.');
    IF p_client_transaction IS NULL THEN
        RAISE EXCEPTION 'a client transaction id is required' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended('inv.client_transaction:' || p_client_transaction::text, 0));
    SELECT entity_id INTO v_existing FROM inv.client_transactions WHERE company_id = p_company AND client_transaction_id = p_client_transaction;
    IF v_existing IS NOT NULL THEN
        RETURN v_existing;
    END IF;
    IF p_store IS NULL OR p_store = c_head_office THEN
        RAISE EXCEPTION 'choose the store of the claim' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM 1 FROM core.stores WHERE company_id = p_company AND id = p_store AND is_active;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'the store was not found or is not active' USING ERRCODE = 'check_violation';
    END IF;
    PERFORM 1 FROM catalog.variants WHERE company_id = p_company AND id = p_variant AND NOT is_deleted;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'the size was not found or has been deleted' USING ERRCODE = 'check_violation';
    END IF;
    IF p_qty IS NULL OR p_qty <= 0 THEN
        RAISE EXCEPTION 'the quantity of a claim must be more than zero' USING ERRCODE = 'check_violation';
    END IF;
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_today FROM platform.companies c WHERE c.id = p_company;
    IF p_date IS NULL OR p_date > v_today THEN
        RAISE EXCEPTION 'the claim date cannot be in the future' USING ERRCODE = 'check_violation';
    END IF;
    INSERT INTO inv.claims (company_id, id, store_id, claim_no, claim_date, variant_id, qty, reason, note, requested_by, created_by)
    VALUES (p_company, v_claim, p_store, core.next_number(p_company, p_store, 'PRODUCT_CLAIM'), p_date, p_variant, p_qty,
            p_reason, NULLIF(btrim(p_note), ''), core.current_user_id(), core.current_user_id());
    INSERT INTO inv.client_transactions (company_id, client_transaction_id, entity_type, entity_id)
    VALUES (p_company, p_client_transaction, 'CLAIM', v_claim);
    RETURN v_claim;
END $function$;

CREATE OR REPLACE FUNCTION inv.ship_transfer(p_company uuid, p_transfer uuid, p_user uuid)
 RETURNS void
 LANGUAGE plpgsql
AS $function$
DECLARE
    t         inv.transfers%ROWTYPE;
    r         record;
    v_short   text;
    v_cost    numeric;
    v_value   numeric := 0;
    v_date    date;
    v_entry   uuid;
    v_transit uuid;
    v_stock   uuid;
BEGIN
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_date FROM platform.companies c WHERE c.id = p_company;
    PERFORM set_config('app.internal_transfer_write', 'on', true);
    SELECT * INTO t FROM inv.transfers WHERE company_id = p_company AND id = p_transfer FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'transfer % not found', p_transfer;
    END IF;
    IF t.status <> 'DRAFT' THEN
        RAISE EXCEPTION 'transfer % is %, only a DRAFT can be shipped', t.id, t.status;
    END IF;

    SELECT string_agg(format('variant %s: need %s, on hand %s', l.variant_id, l.qty_scanned,
                             COALESCE(b.qty_on_hand, 0)), '; ')
      INTO v_short
      FROM inv.transfer_lines l
      LEFT JOIN inv.stock_balances b
             ON b.company_id = l.company_id AND b.store_id = t.from_store_id AND b.variant_id = l.variant_id
     WHERE l.company_id = p_company AND l.transfer_id = p_transfer
       AND l.qty_scanned > COALESCE(b.qty_on_hand, 0);
    IF v_short IS NOT NULL THEN
        RAISE EXCEPTION 'transfer refused, short lines: %', v_short USING ERRCODE = 'check_violation';
    END IF;

    FOR r IN SELECT l.id, l.variant_id, l.qty_scanned
               FROM inv.transfer_lines l
              WHERE l.company_id = p_company AND l.transfer_id = p_transfer AND l.qty_scanned > 0
              ORDER BY l.variant_id
    LOOP
        v_cost := inv.post_stock_move(p_company, t.from_store_id, r.variant_id, -r.qty_scanned,
                                      'TRANSFER_OUT', t.id, NULL, v_date);
        UPDATE inv.transfer_lines
           SET qty_shipped = r.qty_scanned, unit_cost = v_cost
         WHERE company_id = p_company AND id = r.id;
        v_value := v_value + r.qty_scanned * v_cost;
    END LOOP;

    UPDATE inv.transfers
       SET status = 'SHIPPED', shipped_by = p_user, shipped_at = now()
     WHERE company_id = p_company AND id = p_transfer;

    INSERT INTO inv.transfer_events (company_id, transfer_id, event_type, user_id)
    VALUES (p_company, p_transfer, 'SHIP', p_user);

    IF v_value > 0 THEN
        SELECT id INTO v_transit FROM acct.accounts
         WHERE company_id = p_company AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND system_role = 'TRANSIT';
        SELECT id INTO v_stock FROM acct.accounts
         WHERE company_id = p_company AND store_id = t.from_store_id AND system_role = 'STOCK';
        INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
        VALUES (p_company, v_date, t.from_store_id, 'TRANSFER', t.id,
                'Transfer ' || t.transfer_no || ' shipped', p_user)
        RETURNING id INTO v_entry;
        INSERT INTO acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, debit, credit)
        VALUES (p_company, v_entry, v_date, 1, '00000000-0000-0000-0000-000000000000'::uuid, v_transit, core.round_money(p_company, v_value), 0),
               (p_company, v_entry, v_date, 2, t.from_store_id, v_stock, 0, core.round_money(p_company, v_value));
    END IF;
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
    INSERT INTO contacts.customers (company_id, name, is_walk_in)
    VALUES (NEW.id, 'Cash Sale', true);
    RETURN NULL;
END $function$;

CREATE OR REPLACE FUNCTION promo.rebuild_effective_prices(p_company uuid)
 RETURNS bigint
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_now  timestamptz := now();
    v_rows bigint;
    v_del  bigint;
BEGIN
    DROP TABLE IF EXISTS tmp_pairs, tmp_cand, tmp_priced, tmp_pair_state, tmp_final;

    -- 1. every sellable (channel, store, variant) with its list price and current stock
    CREATE TEMP TABLE tmp_pairs ON COMMIT DROP AS
    SELECT c.id AS channel_id, s.id AS store_id, v.id AS variant_id, p.id AS product_id, p.category_id,
           CASE WHEN c.kind = 'STORE_POS' THEN COALESCE(o.sale_price, vp.sale_price)
                ELSE COALESCE(ch.price, vp.sale_price) END AS list_price,
           (SELECT COALESCE(SUM(b.qty_on_hand), 0) FROM inv.stock_balances b
             WHERE b.company_id = c.company_id AND b.variant_id = v.id
               AND (c.kind = 'ONLINE' OR b.store_id = s.id)) AS stock_qty
      FROM integ.channels c
      JOIN core.stores s ON s.company_id = c.company_id
           AND ((c.kind = 'STORE_POS' AND s.id <> '00000000-0000-0000-0000-000000000000'::uuid AND s.is_active) OR (c.kind = 'ONLINE' AND s.id = '00000000-0000-0000-0000-000000000000'::uuid))
      JOIN catalog.variants v ON v.company_id = c.company_id AND NOT v.is_deleted
      JOIN catalog.products p ON p.company_id = v.company_id AND p.id = v.product_id AND NOT p.is_deleted
      JOIN catalog.variant_prices vp ON vp.company_id = v.company_id AND vp.variant_id = v.id
      LEFT JOIN catalog.store_price_overrides o
             ON o.company_id = s.company_id AND o.store_id = s.id AND o.variant_id = v.id
      LEFT JOIN integ.channel_prices ch
             ON ch.company_id = c.company_id AND ch.channel_id = c.id AND ch.variant_id = v.id
     WHERE c.company_id = p_company AND c.is_active;

    -- 2. every published, live rule that covers each pair
    CREATE TEMP TABLE tmp_cand ON COMMIT DROP AS
    SELECT pr.channel_id, pr.store_id, pr.variant_id, pr.list_price,
           r.id AS rule_id, r.ends_at, r.priority, r.discount_type,
           COALESCE(rt.discount_override, r.discount_value) AS disc_value,
           CASE r.target_type WHEN 'VARIANT' THEN 3 WHEN 'PRODUCT' THEN 2 WHEN 'CATEGORY' THEN 1 ELSE 0 END AS specificity
      FROM tmp_pairs pr
      JOIN promo.rules r
        ON r.company_id = p_company AND r.status = 'PUBLISHED' AND NOT r.is_deleted
       AND r.starts_at <= v_now AND (r.ends_at IS NULL OR r.ends_at > v_now)
       AND (r.stock_min IS NULL OR pr.stock_qty >= r.stock_min)
       AND (r.stock_max IS NULL OR pr.stock_qty <= r.stock_max)
      LEFT JOIN promo.rule_targets rt
        ON rt.company_id = r.company_id AND rt.rule_id = r.id
       AND ((r.target_type = 'CATEGORY' AND rt.category_id = pr.category_id)
         OR (r.target_type = 'PRODUCT'  AND rt.product_id  = pr.product_id)
         OR (r.target_type = 'VARIANT'  AND rt.variant_id  = pr.variant_id))
     WHERE (r.target_type = 'ALL' OR rt.id IS NOT NULL)
       AND (NOT EXISTS (SELECT 1 FROM promo.rule_channels rc
                         WHERE rc.company_id = r.company_id AND rc.rule_id = r.id)
         OR EXISTS (SELECT 1 FROM promo.rule_channels rc
                     WHERE rc.company_id = r.company_id AND rc.rule_id = r.id AND rc.channel_id = pr.channel_id))
       AND (NOT EXISTS (SELECT 1 FROM promo.rule_stores rs
                         WHERE rs.company_id = r.company_id AND rs.rule_id = r.id)
         OR EXISTS (SELECT 1 FROM promo.rule_stores rs
                     WHERE rs.company_id = r.company_id AND rs.rule_id = r.id AND rs.store_id = pr.store_id));

    -- 3. price each candidate, rounded per company setting, never above list
    CREATE TEMP TABLE tmp_priced ON COMMIT DROP AS
    SELECT c.channel_id, c.store_id, c.variant_id, c.rule_id, c.ends_at,
           LEAST(c.list_price, core.round_money(p_company,
               CASE c.discount_type
                   WHEN 'PERCENT'     THEN c.list_price * (100 - c.disc_value) / 100.0
                   WHEN 'AMOUNT'      THEN GREATEST(c.list_price - c.disc_value, 0)
                   ELSE c.disc_value
               END)) AS sale_price,
           c.list_price, c.disc_value, c.discount_type
      FROM tmp_cand c;

    -- 4. candidate count and key per pair
    CREATE TEMP TABLE tmp_pair_state ON COMMIT DROP AS
    SELECT channel_id, store_id, variant_id,
           COUNT(*) AS n,
           string_agg(rule_id::text, ',' ORDER BY rule_id) AS cand_key,
           MIN(ends_at) AS min_end
      FROM tmp_priced
     GROUP BY channel_id, store_id, variant_id;

    -- 5. conflict groups: retire any whose candidate set has changed or disappeared
    UPDATE promo.conflict_groups g
       SET status = 'SUPERSEDED'
     WHERE g.company_id = p_company AND g.status IN ('OPEN','RESOLVED')
       AND NOT EXISTS (SELECT 1 FROM tmp_pair_state s
                        WHERE s.channel_id = g.channel_id AND s.store_id = g.store_id
                          AND s.variant_id = g.variant_id AND s.n >= 2 AND s.cand_key = g.candidate_key);

    -- 6. open a group for each conflict that has no active group with the same key
    INSERT INTO promo.conflict_groups (company_id, channel_id, store_id, variant_id, candidate_key, status)
    SELECT p_company, s.channel_id, s.store_id, s.variant_id, s.cand_key, 'OPEN'
      FROM tmp_pair_state s
     WHERE s.n >= 2
       AND NOT EXISTS (SELECT 1 FROM promo.conflict_groups g
                        WHERE g.company_id = p_company AND g.channel_id = s.channel_id
                          AND g.store_id = s.store_id AND g.variant_id = s.variant_id
                          AND g.candidate_key = s.cand_key AND g.status IN ('OPEN','RESOLVED'));

    -- 7. candidate rows for open groups
    DELETE FROM promo.conflict_candidates cc
     WHERE cc.company_id = p_company
       AND cc.group_id IN (SELECT id FROM promo.conflict_groups WHERE company_id = p_company AND status = 'OPEN');

    INSERT INTO promo.conflict_candidates (company_id, group_id, rule_id, sale_price, discount_percent)
    SELECT p_company, g.id, tp.rule_id, tp.sale_price,
           CASE WHEN tp.list_price > 0 THEN ROUND((tp.list_price - tp.sale_price) * 100.0 / tp.list_price, 4) END
      FROM promo.conflict_groups g
      JOIN tmp_priced tp ON tp.channel_id = g.channel_id AND tp.store_id = g.store_id AND tp.variant_id = g.variant_id
     WHERE g.company_id = p_company AND g.status = 'OPEN';

    -- 8. the price each pair should show now
    CREATE TEMP TABLE tmp_final ON COMMIT DROP AS
    SELECT pr.channel_id, pr.store_id, pr.variant_id, pr.list_price,
           CASE WHEN COALESCE(s.n, 0) = 1 THEN tp.sale_price
                WHEN s.n >= 2 AND g.status = 'RESOLVED' THEN ch.sale_price
                ELSE pr.list_price END AS sale_price,
           CASE WHEN COALESCE(s.n, 0) = 1 THEN tp.rule_id
                WHEN s.n >= 2 AND g.status = 'RESOLVED' THEN ch.rule_id END AS rule_id,
           (COALESCE(s.n, 0) >= 2 AND COALESCE(g.status, '') <> 'RESOLVED') AS is_conflict,
           CASE WHEN s.n >= 2 THEN g.id END AS conflict_group_id,
           s.min_end AS valid_until
      FROM tmp_pairs pr
      LEFT JOIN tmp_pair_state s
             ON s.channel_id = pr.channel_id AND s.store_id = pr.store_id AND s.variant_id = pr.variant_id
      LEFT JOIN tmp_priced tp
             ON s.n = 1 AND tp.channel_id = s.channel_id AND tp.store_id = s.store_id AND tp.variant_id = s.variant_id
      LEFT JOIN promo.conflict_groups g
             ON s.n >= 2 AND g.company_id = p_company AND g.channel_id = pr.channel_id
            AND g.store_id = pr.store_id AND g.variant_id = pr.variant_id
            AND g.candidate_key = s.cand_key AND g.status IN ('OPEN','RESOLVED')
      LEFT JOIN tmp_priced ch
             ON g.status = 'RESOLVED' AND ch.channel_id = g.channel_id AND ch.store_id = g.store_id
            AND ch.variant_id = g.variant_id AND ch.rule_id = g.chosen_rule_id;

    -- 9. upsert the result and drop pairs that are no longer sellable
    INSERT INTO promo.effective_prices AS e
        (company_id, channel_id, store_id, variant_id, list_price, sale_price, discount_amount,
         discount_percent, rule_id, is_conflict, conflict_group_id, valid_from, valid_until, computed_at)
    SELECT p_company, f.channel_id, f.store_id, f.variant_id, f.list_price, f.sale_price,
           f.list_price - f.sale_price,
           CASE WHEN f.list_price > 0 THEN ROUND((f.list_price - f.sale_price) * 100.0 / f.list_price, 4) END,
           f.rule_id, f.is_conflict, f.conflict_group_id, v_now, f.valid_until, v_now
      FROM tmp_final f
    ON CONFLICT (company_id, channel_id, store_id, variant_id) DO UPDATE
       SET list_price = EXCLUDED.list_price, sale_price = EXCLUDED.sale_price,
           discount_amount = EXCLUDED.discount_amount, discount_percent = EXCLUDED.discount_percent,
           rule_id = EXCLUDED.rule_id, is_conflict = EXCLUDED.is_conflict,
           conflict_group_id = EXCLUDED.conflict_group_id, valid_from = EXCLUDED.valid_from,
           valid_until = EXCLUDED.valid_until, computed_at = EXCLUDED.computed_at;
    GET DIAGNOSTICS v_rows = ROW_COUNT;            -- rows written (inserted or updated)

    DELETE FROM promo.effective_prices e
     WHERE e.company_id = p_company
       AND NOT EXISTS (SELECT 1 FROM tmp_final f
                        WHERE f.channel_id = e.channel_id AND f.store_id = e.store_id AND f.variant_id = e.variant_id);
    GET DIAGNOSTICS v_del = ROW_COUNT;             -- rows removed

    RETURN v_rows + v_del;
END $function$;

CREATE OR REPLACE FUNCTION sales.post_invoice_journal()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
DECLARE
    h          sales.invoices%ROWTYPE;
    v_lines    int;
    v_net      core.money;
    v_tax      core.money;
    v_cost     core.money;
    v_entry    uuid;
    v_no       int := 1;
    v_cash     core.money;
    v_credit   core.money;
    v_amt      core.money;     -- sales value, taxes excluded (positive for both SALE and RETURN)
    v_tx       core.money;     -- tax (positive)
    v_k        core.money;     -- cost (positive)
    v_customer uuid;
    v_pay      record;
    v_pay_total core.money;
    v_pay_rows int;
BEGIN
    SELECT * INTO h FROM sales.invoices WHERE company_id = NEW.company_id AND id = NEW.id;
    IF h.status <> 'POSTED' OR h.journal_entry_id IS NOT NULL THEN
        RETURN NULL;
    END IF;
    SELECT count(*), COALESCE(sum(net_amount), 0), COALESCE(sum(tax_amount), 0), COALESCE(sum(cost_amount), 0)
      INTO v_lines, v_net, v_tax, v_cost
      FROM sales.invoice_lines WHERE company_id = h.company_id AND invoice_id = h.id;
    IF v_lines = 0 THEN
        RAISE EXCEPTION 'invoice % has no lines', h.id USING ERRCODE = 'check_violation';
    END IF;
    IF v_net <> h.net_amount OR v_tax <> h.tax_amount OR v_cost <> h.cost_amount THEN
        RAISE EXCEPTION 'invoice % header does not match its lines: net %/%, tax %/%, cost %/%',
            h.invoice_no, h.net_amount, v_net, h.tax_amount, v_tax, h.cost_amount, v_cost
            USING ERRCODE = 'check_violation';
    END IF;
    IF h.doc_type = 'SALE' THEN
        v_cash := h.paid_amount - h.change_amount;
        v_credit := h.net_amount - v_cash;
        IF v_cash < 0 OR v_credit < 0 THEN
            RAISE EXCEPTION 'invoice % payment % does not match net %', h.invoice_no, h.paid_amount, h.net_amount
                USING ERRCODE = 'check_violation';
        END IF;
        IF v_credit <> h.credit_amount THEN
            RAISE EXCEPTION 'invoice % unpaid amount % does not match credit amount %', h.invoice_no, v_credit, h.credit_amount
                USING ERRCODE = 'check_violation';
        END IF;
        IF v_credit > 0 AND h.customer_id IS NULL THEN
            RAISE EXCEPTION 'invoice % is a credit sale and needs a customer', h.invoice_no USING ERRCODE = 'check_violation';
        END IF;
        v_amt := h.net_amount - h.tax_amount;
        v_tx := h.tax_amount;
        v_k := h.cost_amount;
        INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
        VALUES (h.company_id, h.sale_date, h.store_id, 'SALE', h.id, 'Sale invoice ' || h.invoice_no, h.created_by)
        RETURNING id INTO v_entry;
        SELECT count(*), COALESCE(sum(amount), 0) INTO v_pay_rows, v_pay_total
          FROM sales.payments WHERE company_id = h.company_id AND invoice_id = h.id;
        IF v_pay_rows = 0 THEN
            -- no payment rows (an invoice written by another route): the cash side is the head-office cash account, as before
            v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'CASH'), NULL, NULL, v_cash, 0, 'Cash received');
        ELSE
            IF v_pay_total <> v_cash THEN
                RAISE EXCEPTION 'invoice % payments add up to % but % was received (paid % less change %)',
                    h.invoice_no, v_pay_total, v_cash, h.paid_amount, h.change_amount USING ERRCODE = 'check_violation';
            END IF;
            FOR v_pay IN SELECT method, payment_account_id, amount FROM sales.payments
                          WHERE company_id = h.company_id AND invoice_id = h.id ORDER BY received_at, id
            LOOP
                v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, v_pay.payment_account_id, NULL, NULL, v_pay.amount, 0,
                                      'Received (' || v_pay.method || ')');
            END LOOP;
        END IF;
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'SUBLEDGER_CONTROL'), 'CUSTOMER', h.customer_id, v_credit, 0, 'Customer balance');
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'SALES'), NULL, NULL, 0, v_amt, 'Sales');
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'TAX_PAYABLE'), NULL, NULL, 0, v_tx, 'Tax');
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'COGS'), NULL, NULL, v_k, 0, 'Cost of goods sold');
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'STOCK'), NULL, NULL, 0, v_k, 'Stock issued');
    ELSIF h.doc_type = 'RETURN' THEN
        IF h.paid_amount <> 0 OR h.change_amount <> 0 THEN
            RAISE EXCEPTION 'invoice % records a cash refund, which is not modelled yet (decision pending)', h.invoice_no
                USING ERRCODE = 'feature_not_supported';
        END IF;
        v_amt := -h.net_amount + h.tax_amount;   -- sales value returned, tax excluded
        v_tx := -h.tax_amount;
        v_k := -h.cost_amount;
        v_credit := -h.net_amount;               -- amount the customer no longer owes
        IF v_amt < 0 OR v_tx < 0 OR v_k < 0 OR v_credit < 0 THEN
            RAISE EXCEPTION 'invoice % return amounts have the wrong sign', h.invoice_no USING ERRCODE = 'check_violation';
        END IF;
        v_customer := h.customer_id;
        INSERT INTO acct.journal_entries (company_id, entry_date, store_id, source_type, source_id, description, posted_by)
        VALUES (h.company_id, h.sale_date, h.store_id, 'SALE_RETURN', h.id, 'Return invoice ' || h.invoice_no, h.created_by)
        RETURNING id INTO v_entry;
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'SALES'), NULL, NULL, v_amt, 0, 'Sales returned');
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'TAX_PAYABLE'), NULL, NULL, v_tx, 0, 'Tax reversed');
        IF v_customer IS NOT NULL THEN
            v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'SUBLEDGER_CONTROL'), 'CUSTOMER', v_customer, 0, v_credit, 'Customer credited');
        ELSE
            v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'SUSPENSE'), NULL, NULL, 0, v_credit, 'Return without customer: accountant to clear');
        END IF;
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'STOCK'), NULL, NULL, v_k, 0, 'Stock returned');
        v_no := acct.add_line(h.company_id, v_entry, h.sale_date, v_no, h.store_id, acct.role_account(h.company_id, 'COGS'), NULL, NULL, 0, v_k, 'Cost of goods reversed');
    END IF;
    UPDATE sales.invoices SET journal_entry_id = v_entry WHERE company_id = h.company_id AND id = h.id;
    RETURN NULL;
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
    SELECT id INTO v_walkin FROM contacts.customers WHERE company_id = p_company AND is_walk_in AND NOT is_deleted;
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

CREATE OR REPLACE FUNCTION sales.post_sale_invoice(p_company uuid, p_store uuid, p_sale_date date, p_client_transaction uuid, p_customer uuid, p_salesman uuid, p_walkin_name text, p_walkin_mobile text, p_device uuid, p_description text, p_lines jsonb, p_payments jsonb, p_change core.money, p_price_change_permission text, p_discount_permission text, p_replaces_invoice uuid DEFAULT NULL::uuid, p_replace_reason text DEFAULT NULL::text, p_unpaid_covered_by_returns bigint DEFAULT 0)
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
    -- Customers get no credit. Only an exchange may leave part of the new items unpaid: the part covered by the goods returned with it.
    IF v_credit > COALESCE(p_unpaid_covered_by_returns, 0) THEN
        RAISE EXCEPTION 'The bill is not fully paid: % is still to be paid. Customers get no credit.', v_credit - COALESCE(p_unpaid_covered_by_returns, 0)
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

INSERT INTO core.stores (company_id, id, code, name, is_head_office)
SELECT id, '00000000-0000-0000-0000-000000000000'::uuid, 'HO', 'Head Office', true FROM platform.companies;
ALTER TABLE core.stores ADD CONSTRAINT stores_head_office_chk CHECK ((is_head_office AND id = '00000000-0000-0000-0000-000000000000'::uuid) OR (NOT is_head_office AND id <> '00000000-0000-0000-0000-000000000000'::uuid));

SET LOCAL session_replication_role = replica;
UPDATE acct.accounts SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE acct.journal_entries SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE acct.journal_lines SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE acct.account_month_balances SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE acct.vouchers SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE acct.voucher_allocations SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE exp.expenses SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE exp.recurring_schedules SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE core.number_series SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
UPDATE catalog.price_events SET store_id = '00000000-0000-0000-0000-000000000000'::uuid WHERE store_id IS NULL;
RESET session_replication_role;

ALTER TABLE acct.account_month_balances DROP CONSTRAINT account_month_balances_key;
ALTER TABLE core.number_series DROP CONSTRAINT number_series_key;
ALTER TABLE acct.vouchers DROP CONSTRAINT vouchers_number_key;
DROP INDEX acct.ux_accounts_system_role;
ALTER TABLE acct.accounts ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE acct.accounts ALTER COLUMN store_id SET DEFAULT '00000000-0000-0000-0000-000000000000'::uuid;
ALTER TABLE acct.journal_entries ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE acct.journal_entries ALTER COLUMN store_id SET DEFAULT '00000000-0000-0000-0000-000000000000'::uuid;
ALTER TABLE acct.journal_lines ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE acct.journal_lines ALTER COLUMN store_id SET DEFAULT '00000000-0000-0000-0000-000000000000'::uuid;
ALTER TABLE acct.account_month_balances ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE acct.account_month_balances ALTER COLUMN store_id SET DEFAULT '00000000-0000-0000-0000-000000000000'::uuid;
ALTER TABLE acct.vouchers ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE acct.voucher_allocations ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE exp.expenses ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE exp.recurring_schedules ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE core.number_series ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE catalog.price_events ALTER COLUMN store_id SET NOT NULL;
ALTER TABLE catalog.price_events ALTER COLUMN store_id SET DEFAULT '00000000-0000-0000-0000-000000000000'::uuid;

ALTER TABLE acct.account_month_balances ADD CONSTRAINT account_month_balances_pkey PRIMARY KEY (company_id, store_id, account_id, period_start);
ALTER TABLE core.number_series ADD CONSTRAINT number_series_pkey PRIMARY KEY (company_id, store_id, series_code, period_key);
ALTER TABLE acct.vouchers ADD CONSTRAINT vouchers_company_id_store_id_voucher_type_voucher_no_key UNIQUE (company_id, store_id, voucher_type, voucher_no);
CREATE UNIQUE INDEX ux_accounts_system_role ON acct.accounts (company_id, store_id, system_role) WHERE system_role IS NOT NULL;
UPDATE acct.accounts SET name = 'Cash in hand (head office)' WHERE system_role = 'CASH' AND store_id = '00000000-0000-0000-0000-000000000000'::uuid AND name = 'Cash in hand';

DROP POLICY store_isolation ON acct.journal_lines;
CREATE POLICY store_isolation ON acct.journal_lines
    USING (core.store_allowed(store_id) OR (store_id = '00000000-0000-0000-0000-000000000000'::uuid AND COALESCE(current_setting('app.internal_transfer_write', true), '') = 'on'))
    WITH CHECK (core.store_allowed(store_id) OR (store_id = '00000000-0000-0000-0000-000000000000'::uuid AND COALESCE(current_setting('app.internal_transfer_write', true), '') = 'on'));
DROP POLICY store_isolation ON acct.account_month_balances;
CREATE POLICY store_isolation ON acct.account_month_balances
    USING (core.store_allowed(store_id) OR (store_id = '00000000-0000-0000-0000-000000000000'::uuid AND COALESCE(current_setting('app.internal_transfer_write', true), '') = 'on'))
    WITH CHECK (core.store_allowed(store_id) OR (store_id = '00000000-0000-0000-0000-000000000000'::uuid AND COALESCE(current_setting('app.internal_transfer_write', true), '') = 'on'));
