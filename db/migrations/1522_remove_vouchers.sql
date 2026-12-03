-- 1522: the vouchers (payment, receipt, expense, journal) are removed: screens, permissions, tables and functions. Journal entries stay, they
-- are what sales, purchases and stock movements post to. Any voucher rows are deleted with the tables, so back up first.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.

-- with no voucher allocations nothing is paid against a bill; the view keeps its columns because other views and functions read it
CREATE OR REPLACE VIEW purch.v_invoice_balance WITH (security_invoker = true) AS
SELECT i.company_id, i.id AS invoice_id, i.store_id, i.vendor_id, i.bill_date, i.due_date, i.net_amount,
       0::numeric AS paid_amount, i.net_amount::numeric AS remaining_amount
  FROM purch.invoices i
 WHERE i.doc_type = 'PURCHASE' AND i.status = 'POSTED';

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
END $function$;

DROP FUNCTION acct.post_voucher;
DROP FUNCTION acct.void_voucher;
DROP FUNCTION acct.resolve_voucher_side;
DROP TABLE acct.voucher_allocations;
DROP TABLE acct.vouchers;

DELETE FROM core.number_series WHERE series_code IN ('PAYMENT_VOUCHER', 'RECEIPT_VOUCHER', 'EXPENSE_VOUCHER', 'JOURNAL_VOUCHER');

DELETE FROM sec.user_permissions WHERE permission_code ~ '^(VOUCHER\.(PAYMENT_VOUCHER|RECEIPT_VOUCHER|EXPENSE_VOUCHER|JOURNAL_VOUCHER|VIEW_VOUCHER|VOUCHER_REPORT)\.|VOUCHER_(POST|DELETE)$)';
DELETE FROM sec.role_template_permissions WHERE permission_code ~ '^(VOUCHER\.(PAYMENT_VOUCHER|RECEIPT_VOUCHER|EXPENSE_VOUCHER|JOURNAL_VOUCHER|VIEW_VOUCHER|VOUCHER_REPORT)\.|VOUCHER_(POST|DELETE)$)';
DELETE FROM sec.permissions WHERE code ~ '^(VOUCHER\.(PAYMENT_VOUCHER|RECEIPT_VOUCHER|EXPENSE_VOUCHER|JOURNAL_VOUCHER|VIEW_VOUCHER|VOUCHER_REPORT)\.|VOUCHER_(POST|DELETE)$)';
