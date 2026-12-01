-- Down of 1513. Audits waiting for approval go back to being counted and the approval history is deleted. Who held the removed grants is not
-- recorded: grant them again where needed (the application refuses them while it treats them as owner-only).
CREATE OR REPLACE FUNCTION inv.post_stock_audit(p_company uuid, p_document uuid, p_include_unscanned boolean) RETURNS uuid
LANGUAGE plpgsql AS $$
DECLARE
    d          inv.documents%ROWTYPE;
    v_today    date;
    v_lines    jsonb;
    v_counted  integer;
    v_matched  integer;
    v_value    numeric;
BEGIN
    PERFORM inv.ensure_permission(p_company, 'STOCK_AUDIT', 'You are not allowed to audit stock.');
    SELECT * INTO d FROM inv.documents WHERE company_id = p_company AND id = p_document AND NOT is_deleted FOR UPDATE;
    IF NOT FOUND OR d.doc_type <> 'AUDIT' THEN
        RAISE EXCEPTION 'the stock audit was not found' USING ERRCODE = 'no_data_found';
    END IF;
    IF d.status = 'POSTED' THEN
        RETURN d.id;
    END IF;
    IF d.status <> 'DRAFT' THEN
        RAISE EXCEPTION 'audit % is %, only an audit that is still being counted can be posted', d.doc_no, d.status USING ERRCODE = 'check_violation';
    END IF;
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_today FROM platform.companies c WHERE c.id = p_company;

    -- lock the stock rows of everything this audit touches, in ascending size order, before reading the book quantities
    PERFORM 1 FROM inv.stock_balances b
     WHERE b.company_id = p_company AND b.store_id = d.store_id
       AND (b.variant_id IN (SELECT s.variant_id FROM inv.stock_audit_scans s WHERE s.company_id = p_company AND s.document_id = d.id)
            OR (COALESCE(p_include_unscanned, false) AND b.qty_on_hand > 0))
     ORDER BY b.variant_id FOR UPDATE;

    WITH counted AS (
        SELECT s.variant_id, sum(s.quantity)::numeric AS counted_qty
          FROM inv.stock_audit_scans s WHERE s.company_id = p_company AND s.document_id = d.id GROUP BY s.variant_id
    ), compared AS (
        SELECT c.variant_id, c.counted_qty, COALESCE(b.qty_on_hand, 0)::numeric AS expected_qty, true AS was_scanned
          FROM counted c LEFT JOIN inv.stock_balances b ON b.company_id = p_company AND b.store_id = d.store_id AND b.variant_id = c.variant_id
        UNION ALL
        SELECT b.variant_id, 0::numeric, b.qty_on_hand::numeric, false
          FROM inv.stock_balances b
         WHERE COALESCE(p_include_unscanned, false) AND b.company_id = p_company AND b.store_id = d.store_id AND b.qty_on_hand > 0
           AND NOT EXISTS (SELECT 1 FROM counted c WHERE c.variant_id = b.variant_id)
    )
    SELECT COALESCE(jsonb_agg(jsonb_build_object('variantId', x.variant_id, 'quantity', x.counted_qty - x.expected_qty,
                                                 'expectedQuantity', x.expected_qty, 'countedQuantity', x.counted_qty,
                                                 'reason', 'Stock audit ' || d.doc_no) ORDER BY x.variant_id)
                    FILTER (WHERE x.counted_qty <> x.expected_qty), '[]'::jsonb),
           count(*) FILTER (WHERE x.was_scanned),
           count(*) FILTER (WHERE x.was_scanned AND x.counted_qty = x.expected_qty)
      INTO v_lines, v_counted, v_matched
      FROM compared x;

    v_value := inv.apply_document_lines(p_company, d.store_id, d.id, v_today, 'AUDIT', v_lines);
    PERFORM inv.post_stock_variance_journal(p_company, d.store_id, v_today, 'STOCK_AUDIT', d.id, 'Stock audit ' || d.doc_no, v_value);
    INSERT INTO inv.document_extras (company_id, document_id, store_id, kind, counted_item_count, matched_item_count, includes_unscanned_items)
    VALUES (p_company, d.id, d.store_id, 'AUDIT_ADJUSTMENT', v_counted, v_matched, COALESCE(p_include_unscanned, false));
    UPDATE inv.documents SET status = 'POSTED', posted_at = now(), posted_by = core.current_user_id() WHERE company_id = p_company AND id = d.id;
    RETURN d.id;
END $$;

DROP FUNCTION inv.send_back_stock_audit(uuid, uuid, text);
DROP FUNCTION inv.request_stock_audit_approval(uuid, uuid, boolean);
DROP TABLE inv.stock_audit_approval_events;
UPDATE inv.documents SET status = 'DRAFT' WHERE status = 'PENDING_APPROVAL';
ALTER TABLE inv.documents DROP CONSTRAINT documents_pending_approval_is_audit_check;
ALTER TABLE inv.documents DROP CONSTRAINT documents_status_check;
ALTER TABLE inv.documents ADD CONSTRAINT documents_status_check
    CHECK (status IN ('DRAFT', 'POSTED', 'APPROVED', 'REJECTED', 'CANCELLED'));
