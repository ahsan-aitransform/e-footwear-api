-- 1532 Ask AI: the owner (and whoever the owner gives DASHBOARDS.ASK_AI.VIEW) asks questions about the business in plain words; a language model
-- writes read-only SQL that the API runs and answers from the rows. This migration gives that SQL a safe place to run:
--
--  * schema ask_ai: views of sales, returns, stock, transfers and purchases, WITHOUT phone numbers, e-mail, CNIC, addresses or salaries.
--    The column comments are what the model reads to understand the data (the API sends them to it), so keep them right when a view changes.
--  * role pos_ai_view_owner (no login) owns the views. It is not the owner of the tables and does not bypass row-level security, so every view is
--    limited by the same company and store policies as the application: the API sets app.company_id / app.store_ids for the person asking.
--    The views also filter on company and store themselves (defence in depth) and are security barriers, so a condition the model writes is
--    never evaluated on rows of another company or store.
--  * role pos_ai_reader (no login) may only read the ask_ai views. The API connects with a login that is a member of it (db/create_ai_login.sql).
--  * rpt.ask_ai_questions: who asked what, which queries ran and what was answered (the rows themselves are not kept).
--
-- Website orders (schema web) are added to ask_ai by the website's own setup, because the web tables do not exist in every POS database.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.

-- Roles are shared by every database of the server, so they are created only when missing.
DO $roles$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pos_ai_view_owner') THEN
        CREATE ROLE pos_ai_view_owner NOLOGIN NOBYPASSRLS NOSUPERUSER NOCREATEDB NOCREATEROLE;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pos_ai_reader') THEN
        CREATE ROLE pos_ai_reader NOLOGIN NOBYPASSRLS NOSUPERUSER NOCREATEDB NOCREATEROLE;
    END IF;
END
$roles$;

CREATE SCHEMA ask_ai AUTHORIZATION postgres;
REVOKE ALL ON SCHEMA ask_ai FROM PUBLIC;

COMMENT ON SCHEMA ask_ai IS 'Shoe shop chain (Pakistan) using the E-Footwear POS. Rules: money columns ending in _rs are whole Pakistani rupees. '
    'Quantities are pairs (pieces). Only rows with status = ''POSTED'' count; ''VOID'' documents were cancelled and never count. '
    'Returns are stored as negative amounts and quantities (type = ''RETURN''), so net sales = sum(net_rs) of POSTED sales including returns, '
    'and pairs sold = sum(quantity) of POSTED sale_lines. An exchange is a return plus a new sale that point to each other (related_invoice_id). '
    'sale_date / bill_date are the business day in the company''s time zone; timestamps are shown in that time zone too. '
    'You only see the stores you are allowed to see.';

-- ---------------------------------------------------------------------------------------------------------------------------------------------
CREATE VIEW ask_ai.stores WITH (security_barrier) AS
SELECT s.id, s.code, s.name, ci.name AS city, s.is_active
  FROM core.stores s
  LEFT JOIN master.cities ci ON ci.company_id = s.company_id AND ci.id = s.city_id
 WHERE s.company_id = core.current_company_id() AND core.store_allowed(s.id);
COMMENT ON VIEW ask_ai.stores IS 'The shops (stores) of the company.';

CREATE VIEW ask_ai.products WITH (security_barrier) AS
SELECT p.id, p.code, p.name, d.name AS department, ca.name AS category, b.name AS brand, se.name AS season, g.name AS gender,
       pt.name AS product_type, p.vendor_id, v.name AS vendor_name, p.status, p.created_at
  FROM catalog.products p
  LEFT JOIN master.departments d    ON d.company_id = p.company_id AND d.id = p.department_id
  LEFT JOIN master.categories ca    ON ca.company_id = p.company_id AND ca.id = p.category_id
  LEFT JOIN master.brands b         ON b.company_id = p.company_id AND b.id = p.brand_id
  LEFT JOIN master.seasons se       ON se.company_id = p.company_id AND se.id = p.season_id
  LEFT JOIN master.genders g        ON g.company_id = p.company_id AND g.id = p.gender_id
  LEFT JOIN master.product_types pt ON pt.company_id = p.company_id AND pt.id = p.product_type_id
  LEFT JOIN contacts.vendors v      ON v.company_id = p.company_id AND v.id = p.vendor_id
 WHERE p.company_id = core.current_company_id() AND NOT p.is_deleted;
COMMENT ON VIEW ask_ai.products IS 'Products (shoe articles). One product has several sizes and colours (product_sizes).';
COMMENT ON COLUMN ask_ai.products.code IS 'Article code shown on labels and invoices.';
COMMENT ON COLUMN ask_ai.products.status IS 'ACTIVE or INACTIVE.';

CREATE VIEW ask_ai.product_sizes WITH (security_barrier) AS
SELECT va.id, va.product_id, p.code AS product_code, p.name AS product_name, va.size_code AS size, co.name AS color, va.barcode,
       vp.sale_price::bigint AS sale_price_rs, vp.purchase_price::bigint AS purchase_price_rs, va.status
  FROM catalog.variants va
  JOIN catalog.products p          ON p.company_id = va.company_id AND p.id = va.product_id
  LEFT JOIN master.colors co       ON co.company_id = va.company_id AND co.id = va.color_id
  LEFT JOIN catalog.variant_prices vp ON vp.company_id = va.company_id AND vp.variant_id = va.id
 WHERE va.company_id = core.current_company_id() AND NOT va.is_deleted AND NOT p.is_deleted;
COMMENT ON VIEW ask_ai.product_sizes IS 'Each size and colour of a product (the sellable item), with its company price.';
COMMENT ON COLUMN ask_ai.product_sizes.id IS 'The size id; other views call it size_id.';
COMMENT ON COLUMN ask_ai.product_sizes.purchase_price_rs IS 'Last purchase price of one pair.';

CREATE VIEW ask_ai.stock WITH (security_barrier) AS
SELECT sb.store_id, st.name AS store_name, sb.variant_id AS size_id, va.product_id, p.code AS product_code, p.name AS product_name,
       va.size_code AS size, co.name AS color, sb.qty_on_hand::numeric AS pairs_on_hand, round(sb.avg_cost::numeric)::bigint AS average_cost_rs,
       sb.last_receipt_at AS last_received_at
  FROM inv.stock_balances sb
  JOIN core.stores st        ON st.company_id = sb.company_id AND st.id = sb.store_id
  JOIN catalog.variants va   ON va.company_id = sb.company_id AND va.id = sb.variant_id
  JOIN catalog.products p    ON p.company_id = sb.company_id AND p.id = va.product_id
  LEFT JOIN master.colors co ON co.company_id = va.company_id AND co.id = va.color_id
 WHERE sb.company_id = core.current_company_id() AND core.store_allowed(sb.store_id);
COMMENT ON VIEW ask_ai.stock IS 'Pairs on hand now, per store and size. Stock value = pairs_on_hand * average_cost_rs.';

CREATE VIEW ask_ai.stock_movements WITH (security_barrier) AS
SELECT sl.store_id, st.name AS store_name, sl.variant_id AS size_id, va.product_id, p.name AS product_name, va.size_code AS size, co.name AS color,
       sl.txn_date AS movement_date, sl.txn_at AS moved_at, sl.doc_type AS movement_type, sl.doc_id AS document_id,
       sl.qty::numeric AS quantity, round(sl.unit_cost::numeric)::bigint AS unit_cost_rs, sl.qty_after::numeric AS pairs_after
  FROM inv.stock_ledger sl
  JOIN core.stores st        ON st.company_id = sl.company_id AND st.id = sl.store_id
  JOIN catalog.variants va   ON va.company_id = sl.company_id AND va.id = sl.variant_id
  JOIN catalog.products p    ON p.company_id = sl.company_id AND p.id = va.product_id
  LEFT JOIN master.colors co ON co.company_id = va.company_id AND co.id = va.color_id
 WHERE sl.company_id = core.current_company_id() AND core.store_allowed(sl.store_id);
COMMENT ON VIEW ask_ai.stock_movements IS 'Every stock change of a size in a store. Large: always filter by movement_date.';
COMMENT ON COLUMN ask_ai.stock_movements.movement_type IS 'OPENING, SALE, SALE_RETURN, SALE_VOID, PURCHASE, PURCHASE_RETURN, ADJUSTMENT, AUDIT, CLAIM, '
    'TRANSFER_OUT, TRANSFER_IN or TRANSFER_FOUND.';
COMMENT ON COLUMN ask_ai.stock_movements.quantity IS 'Pairs in (positive) or out (negative).';
COMMENT ON COLUMN ask_ai.stock_movements.pairs_after IS 'Pairs of this size in this store after the change.';

-- ---------------------------------------------------------------------------------------------------------------------------------------------
CREATE VIEW ask_ai.customers WITH (security_barrier) AS
SELECT cu.id, cu.name, ci.name AS city, cu.customer_type, cu.is_walk_in, cu.status, cu.created_at
  FROM contacts.customers cu
  LEFT JOIN master.cities ci ON ci.company_id = cu.company_id AND ci.id = cu.city_id
 WHERE cu.company_id = core.current_company_id() AND NOT cu.is_deleted;
COMMENT ON VIEW ask_ai.customers IS 'Customers. Contact details are not available here.';
COMMENT ON COLUMN ask_ai.customers.is_walk_in IS 'True for the shared walk-in customer used on sales without a named customer.';

CREATE VIEW ask_ai.salesmen WITH (security_barrier) AS
SELECT sf.id, sf.code, sf.name, sf.designation, sf.is_manager, sf.current_store_id AS store_id, st.name AS store_name, sf.status
  FROM contacts.staff sf
  LEFT JOIN core.stores st ON st.company_id = sf.company_id AND st.id = sf.current_store_id
 WHERE sf.company_id = core.current_company_id() AND NOT sf.is_deleted AND core.store_allowed(sf.current_store_id);
COMMENT ON VIEW ask_ai.salesmen IS 'Staff who can be the salesman of a sale. Salaries and contact details are not available here.';

CREATE VIEW ask_ai.sales WITH (security_barrier) AS
SELECT i.id, i.invoice_no AS invoice_number, i.doc_type AS type, i.status, i.store_id, st.name AS store_name, ch.code AS channel,
       i.sale_date, i.occurred_at AS sold_at, i.customer_id, cu.name AS customer_name, i.salesman_staff_id AS salesman_id, sm.name AS salesman_name,
       i.gross_amount::bigint AS gross_rs, i.line_discount_amount::bigint AS line_discount_rs, i.bill_discount_amount::bigint AS bill_discount_rs,
       i.tax_amount::bigint AS tax_rs, i.net_amount::bigint AS net_rs, i.paid_amount::bigint AS paid_rs, i.credit_amount::bigint AS credit_rs,
       i.cost_amount::bigint AS cost_rs, i.original_invoice_id, i.related_invoice_id
  FROM sales.invoices i
  JOIN core.stores st          ON st.company_id = i.company_id AND st.id = i.store_id
  LEFT JOIN integ.channels ch  ON ch.company_id = i.company_id AND ch.id = i.channel_id
  LEFT JOIN contacts.customers cu ON cu.company_id = i.company_id AND cu.id = i.customer_id
  LEFT JOIN contacts.staff sm  ON sm.company_id = i.company_id AND sm.id = i.salesman_staff_id
 WHERE i.company_id = core.current_company_id() AND core.store_allowed(i.store_id);
COMMENT ON VIEW ask_ai.sales IS 'Sale invoices and return invoices (one row per bill). Count only status = ''POSTED''.';
COMMENT ON COLUMN ask_ai.sales.type IS 'SALE or RETURN. Amounts of a RETURN are negative.';
COMMENT ON COLUMN ask_ai.sales.status IS 'POSTED, or VOID (cancelled, never counts).';
COMMENT ON COLUMN ask_ai.sales.channel IS 'POS (sold in a shop), WEBSITE or SHOPIFY.';
COMMENT ON COLUMN ask_ai.sales.net_rs IS 'Bill total after all discounts: the sale amount to add up.';
COMMENT ON COLUMN ask_ai.sales.credit_rs IS 'Part of the bill left on the customer''s account (not paid yet).';
COMMENT ON COLUMN ask_ai.sales.cost_rs IS 'Cost of the pairs sold. Gross profit = net_rs - tax_rs - cost_rs.';
COMMENT ON COLUMN ask_ai.sales.original_invoice_id IS 'On a RETURN: the sale it returns.';

CREATE VIEW ask_ai.sale_lines WITH (security_barrier) AS
SELECT l.id, l.invoice_id, l.line_no, l.doc_type AS type, i.status, l.store_id, st.name AS store_name, ch.code AS channel, l.sale_date,
       l.product_id, p.code AS product_code, p.name AS product_name, l.variant_id AS size_id, va.size_code AS size, co.name AS color,
       ca.name AS category, b.name AS brand, l.salesman_staff_id AS salesman_id, sm.name AS salesman_name,
       l.qty::numeric AS quantity, l.list_price::bigint AS list_price_rs, l.unit_price::bigint AS unit_price_rs,
       l.discount_amount::bigint AS discount_rs, l.tax_amount::bigint AS tax_rs, l.net_amount::bigint AS net_rs, l.cost_amount::bigint AS cost_rs
  FROM sales.invoice_lines l
  JOIN sales.invoices i        ON i.company_id = l.company_id AND i.id = l.invoice_id
  JOIN core.stores st          ON st.company_id = l.company_id AND st.id = l.store_id
  LEFT JOIN integ.channels ch  ON ch.company_id = l.company_id AND ch.id = l.channel_id
  LEFT JOIN catalog.products p ON p.company_id = l.company_id AND p.id = l.product_id
  LEFT JOIN catalog.variants va ON va.company_id = l.company_id AND va.id = l.variant_id
  LEFT JOIN master.colors co   ON co.company_id = l.company_id AND co.id = l.color_id
  LEFT JOIN master.categories ca ON ca.company_id = l.company_id AND ca.id = l.category_id
  LEFT JOIN master.brands b    ON b.company_id = l.company_id AND b.id = l.brand_id
  LEFT JOIN contacts.staff sm  ON sm.company_id = l.company_id AND sm.id = l.salesman_staff_id
 WHERE l.company_id = core.current_company_id() AND core.store_allowed(l.store_id);
COMMENT ON VIEW ask_ai.sale_lines IS 'The items of each sale and return invoice (one row per size). Use it for best sellers and product comparisons. '
    'Count only status = ''POSTED''; quantity and amounts of RETURN lines are negative.';
COMMENT ON COLUMN ask_ai.sale_lines.invoice_id IS '-> sales.id';
COMMENT ON COLUMN ask_ai.sale_lines.unit_price_rs IS 'Price of one pair after its discount.';
COMMENT ON COLUMN ask_ai.sale_lines.net_rs IS 'Line total after discounts.';

CREATE VIEW ask_ai.sale_payments WITH (security_barrier) AS
SELECT pa.invoice_id, pa.store_id, st.name AS store_name, pa.sale_date, pa.method, pa.amount::bigint AS amount_rs, pa.received_at
  FROM sales.payments pa
  JOIN core.stores st ON st.company_id = pa.company_id AND st.id = pa.store_id
 WHERE pa.company_id = core.current_company_id() AND core.store_allowed(pa.store_id);
COMMENT ON VIEW ask_ai.sale_payments IS 'Money received for sales, by payment method. Join sales on invoice_id to leave out VOID sales.';
COMMENT ON COLUMN ask_ai.sale_payments.method IS 'Payment method code, e.g. CASH, CARD, BANK_TRANSFER, or one the company created (JAZZCASH ...).';

-- ---------------------------------------------------------------------------------------------------------------------------------------------
CREATE VIEW ask_ai.transfers WITH (security_barrier) AS
SELECT t.id, t.transfer_code, t.transfer_no AS transfer_number, t.from_store_id, fs.name AS from_store_name, t.to_store_id, ts.name AS to_store_name,
       t.status, t.created_at, t.shipped_at, t.closed_at
  FROM inv.transfers t
  JOIN core.stores fs ON fs.company_id = t.company_id AND fs.id = t.from_store_id
  JOIN core.stores ts ON ts.company_id = t.company_id AND ts.id = t.to_store_id
 WHERE t.company_id = core.current_company_id() AND NOT t.is_deleted
   AND (core.store_allowed(t.from_store_id) OR core.store_allowed(t.to_store_id));
COMMENT ON VIEW ask_ai.transfers IS 'Stock sent from one store to another.';
COMMENT ON COLUMN ask_ai.transfers.status IS 'DRAFT, SHIPPED, RECEIVING, COMPLETED, COMPLETED_WITH_MISSING or CANCELLED.';

CREATE VIEW ask_ai.transfer_lines WITH (security_barrier) AS
SELECT tl.transfer_id, tl.variant_id AS size_id, va.product_id, p.name AS product_name, va.size_code AS size, co.name AS color,
       tl.qty_shipped::numeric AS pairs_sent, tl.qty_received::numeric AS pairs_received, tl.qty_missing::numeric AS pairs_missing
  FROM inv.transfer_lines tl
  JOIN inv.transfers t       ON t.company_id = tl.company_id AND t.id = tl.transfer_id
  JOIN catalog.variants va   ON va.company_id = tl.company_id AND va.id = tl.variant_id
  JOIN catalog.products p    ON p.company_id = tl.company_id AND p.id = va.product_id
  LEFT JOIN master.colors co ON co.company_id = va.company_id AND co.id = va.color_id
 WHERE tl.company_id = core.current_company_id() AND NOT t.is_deleted
   AND (core.store_allowed(t.from_store_id) OR core.store_allowed(t.to_store_id));
COMMENT ON VIEW ask_ai.transfer_lines IS 'The sizes of each transfer. transfer_id -> transfers.id';

-- ---------------------------------------------------------------------------------------------------------------------------------------------
CREATE VIEW ask_ai.vendors WITH (security_barrier) AS
SELECT v.id, v.code, v.name, ci.name AS city, v.status, v.credit_limit::bigint AS credit_limit_rs,
       (coalesce(vb.credit_total, 0) - coalesce(vb.debit_total, 0))::bigint AS amount_owed_rs, vb.last_entry_date
  FROM contacts.vendors v
  LEFT JOIN master.cities ci ON ci.company_id = v.company_id AND ci.id = v.city_id
  LEFT JOIN contacts.vendor_balances vb ON vb.company_id = v.company_id AND vb.vendor_id = v.id
 WHERE v.company_id = core.current_company_id() AND NOT v.is_deleted;
COMMENT ON VIEW ask_ai.vendors IS 'Suppliers. Contact details are not available here.';
COMMENT ON COLUMN ask_ai.vendors.amount_owed_rs IS 'What the company still owes the vendor (negative = the vendor owes the company).';

CREATE VIEW ask_ai.purchases WITH (security_barrier) AS
SELECT pi.id, pi.invoice_no AS invoice_number, pi.doc_type AS type, pi.status, pi.store_id, st.name AS store_name, pi.vendor_id, v.name AS vendor_name,
       pi.vendor_bill_no AS vendor_bill_number, pi.bill_date, pi.received_on, pi.due_date, pi.gross_amount::bigint AS gross_rs,
       pi.discount_amount::bigint AS discount_rs, pi.tax_amount::bigint AS tax_rs, pi.net_amount::bigint AS net_rs, pi.created_at
  FROM purch.invoices pi
  JOIN core.stores st        ON st.company_id = pi.company_id AND st.id = pi.store_id
  LEFT JOIN contacts.vendors v ON v.company_id = pi.company_id AND v.id = pi.vendor_id
 WHERE pi.company_id = core.current_company_id() AND core.store_allowed(pi.store_id);
COMMENT ON VIEW ask_ai.purchases IS 'Purchase invoices (stock bought from vendors) and purchase returns (stock sent back). Count only status = ''POSTED''.';
COMMENT ON COLUMN ask_ai.purchases.type IS 'PURCHASE or RETURN. Amounts of a RETURN are negative.';

CREATE VIEW ask_ai.purchase_lines WITH (security_barrier) AS
SELECT pl.id, pl.invoice_id, pi.doc_type AS type, pi.status, pi.store_id, st.name AS store_name, pi.bill_date, pi.vendor_id,
       va.product_id, p.name AS product_name, pl.variant_id AS size_id, va.size_code AS size, co.name AS color,
       pl.qty::numeric AS quantity, pl.unit_cost::bigint AS unit_cost_rs, pl.line_amount::bigint AS line_amount_rs
  FROM purch.invoice_lines pl
  JOIN purch.invoices pi     ON pi.company_id = pl.company_id AND pi.id = pl.invoice_id
  JOIN core.stores st        ON st.company_id = pi.company_id AND st.id = pi.store_id
  JOIN catalog.variants va   ON va.company_id = pl.company_id AND va.id = pl.variant_id
  JOIN catalog.products p    ON p.company_id = pl.company_id AND p.id = va.product_id
  LEFT JOIN master.colors co ON co.company_id = va.company_id AND co.id = va.color_id
 WHERE pl.company_id = core.current_company_id() AND core.store_allowed(pi.store_id);
COMMENT ON VIEW ask_ai.purchase_lines IS 'The sizes bought on each purchase (negative quantity on a RETURN). invoice_id -> purchases.id';

-- ---------------------------------------------------------------------------------------------------------------------------------------------
-- Ownership and rights. The view owner reads the tables (row-level security still applies to it); the reader reads only the views.
DO $grants$
DECLARE
    v record;
BEGIN
    FOR v IN SELECT c.relname FROM pg_class c WHERE c.relnamespace = 'ask_ai'::regnamespace AND c.relkind = 'v' LOOP
        EXECUTE format('ALTER VIEW ask_ai.%I OWNER TO pos_ai_view_owner', v.relname);
    END LOOP;
END
$grants$;

GRANT USAGE ON SCHEMA core, master, catalog, contacts, inv, sales, purch, integ TO pos_ai_view_owner;
GRANT SELECT ON core.stores, master.cities, master.departments, master.categories, master.brands, master.seasons, master.genders,
                master.product_types, master.colors, catalog.products, catalog.variants, catalog.variant_prices, inv.stock_balances,
                inv.stock_ledger, inv.transfers, inv.transfer_lines, contacts.customers, contacts.staff, contacts.vendors, contacts.vendor_balances,
                sales.invoices, sales.invoice_lines, sales.payments, integ.channels, purch.invoices, purch.invoice_lines
             TO pos_ai_view_owner;

GRANT USAGE ON SCHEMA ask_ai TO pos_ai_reader;
GRANT SELECT ON ALL TABLES IN SCHEMA ask_ai TO pos_ai_reader;
-- The views call these when the reader queries them.
GRANT EXECUTE ON FUNCTION core.current_company_id(), core.store_allowed(uuid) TO pos_ai_view_owner, pos_ai_reader;

-- ---------------------------------------------------------------------------------------------------------------------------------------------
CREATE TABLE rpt.ask_ai_questions (
    company_id           uuid NOT NULL REFERENCES platform.companies(id),
    id                   uuid NOT NULL DEFAULT uuidv7(),
    user_id              uuid NOT NULL DEFAULT core.current_user_id(),
    question             text NOT NULL CHECK (length(question) BETWEEN 1 AND 500),
    answer               text,
    steps                jsonb NOT NULL DEFAULT '[]'::jsonb,
    status               text NOT NULL CHECK (status IN ('ANSWERED', 'FAILED', 'LIMIT_REACHED', 'STOPPED')),
    error_message        text,
    model                text,
    total_tokens         integer,
    duration_milliseconds integer,
    created_at           timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (company_id, id)
);
COMMENT ON TABLE rpt.ask_ai_questions IS 'Ask AI log: one row per question with the queries the model ran (not their rows). Read by the owner to check use.';
CREATE INDEX ix_ask_ai_questions_user ON rpt.ask_ai_questions (company_id, user_id, created_at DESC);

CREATE TRIGGER trg_no_change BEFORE UPDATE OR DELETE ON rpt.ask_ai_questions
    FOR EACH ROW EXECUTE FUNCTION core.forbid_update_delete();

SELECT core.enable_rls('rpt.ask_ai_questions'::regclass, false);
GRANT SELECT, INSERT ON rpt.ask_ai_questions TO pos_app;
