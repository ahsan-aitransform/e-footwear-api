-- Rolls back 1522: the voucher tables, functions and the payment check of voiding come back EMPTY. Voucher rows are only in the backup.
-- The API adds the voucher permissions again when an earlier version starts; who held them is not restored.

CREATE TABLE acct.voucher_allocations (
    company_id uuid NOT NULL,
    id uuid DEFAULT uuidv7() NOT NULL,
    voucher_id uuid NOT NULL,
    store_id uuid,
    sale_invoice_id uuid,
    purchase_invoice_id uuid,
    expense_id uuid,
    payroll_line_id uuid,
    amount core.money NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT voucher_allocations_amount_check CHECK (((amount)::bigint > 0)),
    CONSTRAINT voucher_allocations_check CHECK (((((((sale_invoice_id IS NOT NULL))::integer + ((purchase_invoice_id IS NOT NULL))::integer) + ((expense_id IS NOT NULL))::integer) + ((payroll_line_id IS NOT NULL))::integer) = 1))
);

ALTER TABLE ONLY acct.voucher_allocations FORCE ROW LEVEL SECURITY;

ALTER TABLE acct.voucher_allocations OWNER TO postgres;

CREATE TABLE acct.vouchers (
    company_id uuid NOT NULL,
    id uuid DEFAULT uuidv7() NOT NULL,
    store_id uuid,
    voucher_type text NOT NULL,
    voucher_no bigint NOT NULL,
    voucher_date date NOT NULL,
    debit_account_id uuid NOT NULL,
    credit_account_id uuid NOT NULL,
    amount core.money NOT NULL,
    payment_mode text,
    ref_no text,
    description text,
    journal_entry_id uuid NOT NULL,
    status text DEFAULT 'POSTED'::text NOT NULL,
    void_reason text,
    voided_by uuid,
    voided_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    created_by uuid,
    updated_at timestamp with time zone,
    updated_by uuid,
    row_ver bigint DEFAULT 1 NOT NULL,
    client_transaction_id uuid,
    customer_id uuid,
    vendor_id uuid,
    staff_id uuid,
    CONSTRAINT vouchers_amount_check CHECK (((amount)::bigint > 0)),
    CONSTRAINT vouchers_check CHECK ((debit_account_id <> credit_account_id)),
    CONSTRAINT vouchers_one_contact_chk CHECK ((num_nonnulls(customer_id, vendor_id, staff_id) <= 1)),
    CONSTRAINT vouchers_payment_mode_check CHECK ((payment_mode = ANY (ARRAY['CASH'::text, 'BANK'::text, 'CHEQUE'::text, 'ONLINE'::text, 'OTHER'::text]))),
    CONSTRAINT vouchers_status_check CHECK ((status = ANY (ARRAY['POSTED'::text, 'VOID'::text]))),
    CONSTRAINT vouchers_voucher_type_check CHECK ((voucher_type = ANY (ARRAY['PAYMENT'::text, 'RECEIPT'::text, 'EXPENSE'::text, 'JOURNAL'::text])))
);

ALTER TABLE ONLY acct.vouchers FORCE ROW LEVEL SECURITY;

ALTER TABLE acct.vouchers OWNER TO postgres;

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_allocations_pkey PRIMARY KEY (company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_number_key UNIQUE NULLS NOT DISTINCT (company_id, store_id, voucher_type, voucher_no);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_pkey PRIMARY KEY (company_id, id);

CREATE INDEX ix_alloc_expense ON acct.voucher_allocations USING btree (company_id, expense_id) WHERE (expense_id IS NOT NULL);

CREATE INDEX ix_alloc_purchase ON acct.voucher_allocations USING btree (company_id, purchase_invoice_id) WHERE (purchase_invoice_id IS NOT NULL);

CREATE INDEX ix_alloc_sale ON acct.voucher_allocations USING btree (company_id, sale_invoice_id) WHERE (sale_invoice_id IS NOT NULL);

CREATE INDEX ix_vouchers_customer ON acct.vouchers USING btree (company_id, customer_id) WHERE (customer_id IS NOT NULL);

CREATE INDEX ix_vouchers_date ON acct.vouchers USING btree (company_id, store_id, voucher_date);

CREATE INDEX ix_vouchers_staff ON acct.vouchers USING btree (company_id, staff_id) WHERE (staff_id IS NOT NULL);

CREATE INDEX ix_vouchers_vendor ON acct.vouchers USING btree (company_id, vendor_id) WHERE (vendor_id IS NOT NULL);

CREATE UNIQUE INDEX ux_vouchers_client_transaction ON acct.vouchers USING btree (company_id, client_transaction_id) WHERE (client_transaction_id IS NOT NULL);

CREATE TRIGGER trg_audit AFTER INSERT OR DELETE OR UPDATE ON acct.vouchers FOR EACH ROW EXECUTE FUNCTION audit.log_row_change();

CREATE TRIGGER trg_touch BEFORE UPDATE ON acct.vouchers FOR EACH ROW EXECUTE FUNCTION core.touch_row();

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_alloc_expense_fk FOREIGN KEY (company_id, expense_id) REFERENCES exp.expenses(company_id, id);

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_alloc_payroll_fk FOREIGN KEY (company_id, payroll_line_id) REFERENCES hr.payroll_lines(company_id, id);

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_alloc_purchase_fk FOREIGN KEY (company_id, purchase_invoice_id) REFERENCES purch.invoices(company_id, id);

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_alloc_sale_fk FOREIGN KEY (company_id, sale_invoice_id) REFERENCES sales.invoices(company_id, id);

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_allocations_company_id_fkey FOREIGN KEY (company_id) REFERENCES platform.companies(id);

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_allocations_company_id_store_id_fkey FOREIGN KEY (company_id, store_id) REFERENCES core.stores(company_id, id);

ALTER TABLE ONLY acct.voucher_allocations
    ADD CONSTRAINT voucher_allocations_company_id_voucher_id_fkey FOREIGN KEY (company_id, voucher_id) REFERENCES acct.vouchers(company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_credit_account_id_fkey FOREIGN KEY (company_id, credit_account_id) REFERENCES acct.accounts(company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_customer_id_fkey FOREIGN KEY (company_id, customer_id) REFERENCES contacts.customers(company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_debit_account_id_fkey FOREIGN KEY (company_id, debit_account_id) REFERENCES acct.accounts(company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_fkey FOREIGN KEY (company_id) REFERENCES platform.companies(id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_journal_entry_id_fkey FOREIGN KEY (company_id, journal_entry_id) REFERENCES acct.journal_entries(company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_staff_id_fkey FOREIGN KEY (company_id, staff_id) REFERENCES contacts.staff(company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_store_id_fkey FOREIGN KEY (company_id, store_id) REFERENCES core.stores(company_id, id);

ALTER TABLE ONLY acct.vouchers
    ADD CONSTRAINT vouchers_company_id_vendor_id_fkey FOREIGN KEY (company_id, vendor_id) REFERENCES contacts.vendors(company_id, id);

CREATE POLICY store_isolation ON acct.voucher_allocations AS RESTRICTIVE USING (core.store_allowed(store_id)) WITH CHECK (core.store_allowed(store_id));

CREATE POLICY store_isolation ON acct.vouchers AS RESTRICTIVE USING (core.store_allowed(store_id)) WITH CHECK (core.store_allowed(store_id));

CREATE POLICY tenant_isolation ON acct.voucher_allocations USING ((company_id = ( SELECT core.current_company_id() AS current_company_id))) WITH CHECK ((company_id = ( SELECT core.current_company_id() AS current_company_id)));

CREATE POLICY tenant_isolation ON acct.vouchers USING ((company_id = ( SELECT core.current_company_id() AS current_company_id))) WITH CHECK ((company_id = ( SELECT core.current_company_id() AS current_company_id)));

ALTER TABLE acct.voucher_allocations ENABLE ROW LEVEL SECURITY;

ALTER TABLE acct.vouchers ENABLE ROW LEVEL SECURITY;

GRANT SELECT,INSERT,UPDATE ON TABLE acct.voucher_allocations TO pos_app;

GRANT SELECT,INSERT,UPDATE ON TABLE acct.vouchers TO pos_app;

CREATE OR REPLACE FUNCTION sales.void_one_invoice(p_company uuid, p_invoice uuid, p_reason text, p_partner uuid)
 RETURNS void
 LANGUAGE plpgsql
AS $function$
DECLARE
    h          sales.invoices%ROWTYPE;
    l          record;
    v_restore  numeric;
    v_on_hand  numeric;
BEGIN
    SELECT * INTO h FROM sales.invoices WHERE company_id = p_company AND id = p_invoice FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'the invoice was not found' USING ERRCODE = 'check_violation';
    END IF;
    IF h.status = 'VOID' THEN
        RAISE EXCEPTION 'invoice % is already void', h.invoice_no USING ERRCODE = 'check_violation';
    END IF;

    IF h.doc_type = 'SALE' THEN
        IF EXISTS (SELECT 1
                     FROM sales.invoice_lines rl
                     JOIN sales.invoices r ON r.company_id = rl.company_id AND r.id = rl.invoice_id
                    WHERE rl.company_id = p_company AND rl.doc_type = 'RETURN' AND r.status = 'POSTED' AND r.id IS DISTINCT FROM p_partner
                      AND rl.original_line_id IN (SELECT id FROM sales.invoice_lines WHERE company_id = p_company AND invoice_id = p_invoice)) THEN
            RAISE EXCEPTION 'invoice % has returns: void the returns first', h.invoice_no USING ERRCODE = 'check_violation';
        END IF;
        IF EXISTS (SELECT 1 FROM acct.voucher_allocations va
                     JOIN acct.vouchers v ON v.company_id = va.company_id AND v.id = va.voucher_id AND v.status = 'POSTED'
                    WHERE va.company_id = p_company AND va.sale_invoice_id = p_invoice) THEN
            RAISE EXCEPTION 'invoice % has payments settled against it: void those receipt vouchers first', h.invoice_no USING ERRCODE = 'check_violation';
        END IF;
    END IF;

    FOR l IN SELECT il.id, il.sale_date, il.variant_id, il.qty, il.unit_cost
               FROM sales.invoice_lines il
              WHERE il.company_id = p_company AND il.invoice_id = p_invoice
              ORDER BY il.variant_id, il.line_no
    LOOP
        IF h.doc_type = 'SALE' THEN
            -- a sale taken out through the offline route may have posted less than it sold: put back only what left
            v_restore := COALESCE((SELECT ssp.posted_qty FROM inv.sale_stock_posts ssp
                                    WHERE ssp.company_id = p_company AND ssp.invoice_line_id = l.id AND ssp.line_sale_date = l.sale_date), l.qty);
            IF v_restore > 0 THEN
                PERFORM inv.post_stock_move(p_company, h.store_id, l.variant_id, v_restore, 'SALE_VOID', p_invoice, l.unit_cost, CURRENT_DATE);
            END IF;
        ELSE
            SELECT COALESCE((SELECT qty_on_hand FROM inv.stock_balances
                              WHERE company_id = p_company AND store_id = h.store_id AND variant_id = l.variant_id), 0) INTO v_on_hand;
            IF v_on_hand < -l.qty THEN
                RAISE EXCEPTION 'return % cannot be voided: the returned goods are no longer in stock (% on hand, % needed)',
                    h.invoice_no, trim_scale(v_on_hand), trim_scale(-l.qty) USING ERRCODE = 'check_violation';
            END IF;
            PERFORM inv.post_stock_move(p_company, h.store_id, l.variant_id, l.qty, 'SALE_VOID', p_invoice, NULL, CURRENT_DATE);
        END IF;
    END LOOP;

    UPDATE sales.invoices
       SET status = 'VOID', void_reason = btrim(p_reason), voided_by = core.current_user_id(), voided_at = now()
     WHERE company_id = p_company AND id = p_invoice;
END $function$
;

CREATE OR REPLACE FUNCTION acct.resolve_voucher_side(p_company uuid, p_account uuid, p_contact_kind text, p_contact_id uuid, p_side text)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_control uuid;
    v_account acct.accounts%ROWTYPE;
BEGIN
    IF (p_contact_kind IS NULL) <> (p_contact_id IS NULL) THEN
        RAISE EXCEPTION 'name both the kind and the id of the contact on the % side', p_side USING ERRCODE = 'check_violation';
    END IF;
    IF p_contact_id IS NOT NULL THEN
        PERFORM 1 WHERE acct.contact_exists(p_company, p_contact_kind, p_contact_id);
        IF NOT FOUND THEN
            RAISE EXCEPTION 'contact % was not found (% side)', p_contact_id, p_side USING ERRCODE = 'check_violation';
        END IF;
        v_control := acct.role_account(p_company, 'SUBLEDGER_CONTROL');
        IF p_account IS NOT NULL AND p_account <> v_control THEN
            RAISE EXCEPTION 'a contact on the % side is posted to the subledger control account: do not name another account', p_side
                USING ERRCODE = 'check_violation';
        END IF;
        RETURN v_control;
    END IF;
    IF p_account IS NULL THEN
        RAISE EXCEPTION 'name an account or a contact on the % side', p_side USING ERRCODE = 'check_violation';
    END IF;
    SELECT * INTO v_account FROM acct.accounts a WHERE a.company_id = p_company AND a.id = p_account;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'account % was not found (% side)', p_account, p_side USING ERRCODE = 'check_violation';
    END IF;
    IF NOT v_account.is_active OR NOT v_account.is_postable THEN
        RAISE EXCEPTION 'account % cannot be posted to (inactive or a heading account)', v_account.code USING ERRCODE = 'check_violation';
    END IF;
    IF v_account.is_subledger_control THEN
        RAISE EXCEPTION 'account % is the subledger control account: choose the customer, vendor or staff member instead', v_account.code USING ERRCODE = 'check_violation';
    END IF;
    IF v_account.system_role IN ('STOCK', 'TRANSIT') THEN
        RAISE EXCEPTION 'account % (%) is posted by stock documents, not by vouchers', v_account.code, v_account.system_role
            USING ERRCODE = 'check_violation';
    END IF;
    RETURN v_account.id;
END $function$
;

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
    -- no store means the voucher belongs to the company itself (only people who may work in every store can post it)
    IF p_store IS NOT NULL THEN
        PERFORM 1 FROM core.stores s WHERE s.company_id = p_company AND s.id = p_store AND s.is_active;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'store % was not found or is not active', p_store USING ERRCODE = 'check_violation';
        END IF;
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
END $function$
;

CREATE OR REPLACE FUNCTION acct.void_voucher(p_company uuid, p_voucher uuid, p_reason text)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_voucher acct.vouchers%ROWTYPE;
    v_reversal uuid;
BEGIN
    PERFORM sec.require_permission(p_company, core.current_user_id(), 'VOUCHER_DELETE');
    IF p_reason IS NULL OR btrim(p_reason) = '' THEN
        RAISE EXCEPTION 'a reason is needed to void a voucher' USING ERRCODE = 'check_violation';
    END IF;

    SELECT * INTO v_voucher FROM acct.vouchers v WHERE v.company_id = p_company AND v.id = p_voucher FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'voucher % was not found', p_voucher USING ERRCODE = 'check_violation';
    END IF;
    IF v_voucher.status = 'VOID' THEN
        RAISE EXCEPTION 'voucher % is already void', v_voucher.voucher_no USING ERRCODE = 'check_violation';
    END IF;

    v_reversal := acct.reverse_entry(p_company, v_voucher.journal_entry_id, 'VOUCHER_VOID', v_voucher.id,
                                     'Void of ' || lower(v_voucher.voucher_type) || ' voucher ' || v_voucher.voucher_no);
    UPDATE acct.vouchers
       SET status = 'VOID', void_reason = btrim(p_reason), voided_by = core.current_user_id(), voided_at = now()
     WHERE company_id = p_company AND id = p_voucher;
    RETURN v_reversal;
END $function$
;
CREATE OR REPLACE VIEW purch.v_invoice_balance WITH (security_invoker = true) AS  SELECT i.company_id,
    i.id AS invoice_id,
    i.store_id,
    i.vendor_id,
    i.bill_date,
    i.due_date,
    i.net_amount,
    COALESCE(a.paid, 0::numeric) AS paid_amount,
    i.net_amount::numeric - COALESCE(a.paid, 0::numeric) AS remaining_amount
   FROM purch.invoices i
     LEFT JOIN ( SELECT va.company_id,
            va.purchase_invoice_id,
            sum(va.amount::bigint) AS paid
           FROM acct.voucher_allocations va
             JOIN acct.vouchers v ON v.company_id = va.company_id AND v.id = va.voucher_id AND v.status = 'POSTED'::text
          WHERE va.purchase_invoice_id IS NOT NULL
          GROUP BY va.company_id, va.purchase_invoice_id) a ON a.company_id = i.company_id AND a.purchase_invoice_id = i.id
  WHERE i.doc_type = 'PURCHASE'::text AND i.status = 'POSTED'::text;
GRANT EXECUTE ON FUNCTION acct.void_voucher(uuid,uuid,text) TO pos_app;
