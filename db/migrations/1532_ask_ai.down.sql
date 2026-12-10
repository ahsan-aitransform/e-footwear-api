-- Down of 1532: the Ask AI views and log are removed. The roles pos_ai_view_owner and pos_ai_reader are shared by every database of the
-- server, so they are left in place (drop them by hand when no database uses them: DROP ROLE pos_ai_reader, pos_ai_view_owner).
DROP TABLE rpt.ask_ai_questions;
DROP SCHEMA ask_ai CASCADE;
REVOKE EXECUTE ON FUNCTION core.current_company_id(), core.store_allowed(uuid) FROM pos_ai_view_owner, pos_ai_reader;
REVOKE SELECT ON core.stores, master.cities, master.departments, master.categories, master.brands, master.seasons, master.genders,
                 master.product_types, master.colors, catalog.products, catalog.variants, catalog.variant_prices, inv.stock_balances,
                 inv.stock_ledger, inv.transfers, inv.transfer_lines, contacts.customers, contacts.staff, contacts.vendors, contacts.vendor_balances,
                 sales.invoices, sales.invoice_lines, sales.payments, integ.channels, purch.invoices, purch.invoice_lines
              FROM pos_ai_view_owner;
REVOKE USAGE ON SCHEMA core, master, catalog, contacts, inv, sales, purch, integ FROM pos_ai_view_owner;
-- The website's setup (orvi-fashion src/db/pos/efootwear-ask-ai.sql) let the view owner read its orders, when the web schema is there.
DO $web$
BEGIN
    IF to_regnamespace('web') IS NOT NULL THEN
        EXECUTE 'REVOKE ALL ON ALL TABLES IN SCHEMA web FROM pos_ai_view_owner';
        EXECUTE 'REVOKE USAGE ON SCHEMA web FROM pos_ai_view_owner';
    END IF;
END
$web$;
DELETE FROM sec.role_template_permissions WHERE permission_code = 'DASHBOARDS.ASK_AI.VIEW';
DELETE FROM sec.user_permissions WHERE permission_code = 'DASHBOARDS.ASK_AI.VIEW';
DELETE FROM sec.permissions WHERE code = 'DASHBOARDS.ASK_AI.VIEW';
