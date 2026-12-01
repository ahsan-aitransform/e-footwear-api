-- 1513 A stock audit is approved by the company owner alone.
--
--  * The person who counted asks for approval: the audit becomes PENDING_APPROVAL, takes no more scans and cannot be deleted.
--  * The owner approves it (the differences are posted) or sends it back with a reason (it is counted again). The owner may also post
--    an audit they counted themselves, without a request.
--  * Every request, send-back and approval is kept.
--  * INVOICE.STOCK_AUDIT.APPROVE belongs to the owner only (EFootwear.Domain OwnerOnlyPermissions): the grants that existed are removed.
--
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.

ALTER TABLE inv.documents DROP CONSTRAINT documents_status_check;
ALTER TABLE inv.documents ADD CONSTRAINT documents_status_check
    CHECK (status IN ('DRAFT', 'PENDING_APPROVAL', 'POSTED', 'APPROVED', 'REJECTED', 'CANCELLED'));
ALTER TABLE inv.documents ADD CONSTRAINT documents_pending_approval_is_audit_check
    CHECK (status <> 'PENDING_APPROVAL' OR doc_type = 'AUDIT');

CREATE TABLE inv.stock_audit_approval_events (
    company_id               uuid NOT NULL REFERENCES platform.companies(id),
    id                       uuid NOT NULL DEFAULT uuidv7(),
    document_id              uuid NOT NULL,
    store_id                 uuid NOT NULL,
    event_type               text NOT NULL CHECK (event_type IN ('REQUESTED', 'SENT_BACK', 'APPROVED')),
    includes_unscanned_items boolean NOT NULL DEFAULT false,
    note                     text,
    created_at               timestamptz NOT NULL DEFAULT now(),
    created_by               uuid DEFAULT core.current_user_id(),
    PRIMARY KEY (company_id, id),
    FOREIGN KEY (company_id, document_id) REFERENCES inv.documents(company_id, id),
    FOREIGN KEY (company_id, store_id)    REFERENCES core.stores(company_id, id),
    CHECK (event_type <> 'SENT_BACK' OR note IS NOT NULL)
);
CREATE INDEX ix_stock_audit_approval_events_document ON inv.stock_audit_approval_events (company_id, document_id, created_at DESC);
CREATE TRIGGER trg_no_change BEFORE UPDATE OR DELETE ON inv.stock_audit_approval_events
    FOR EACH ROW EXECUTE FUNCTION core.forbid_update_delete();
SELECT core.enable_rls('inv.stock_audit_approval_events'::regclass, true);
GRANT SELECT, INSERT ON inv.stock_audit_approval_events TO pos_app;

CREATE FUNCTION inv.request_stock_audit_approval(p_company uuid, p_document uuid, p_include_unscanned boolean) RETURNS void
LANGUAGE plpgsql AS $$
DECLARE
    d         inv.documents%ROWTYPE;
    v_include boolean := COALESCE(p_include_unscanned, false);
BEGIN
    PERFORM inv.ensure_permission(p_company, 'STOCK_AUDIT', 'You are not allowed to audit stock.');
    SELECT * INTO d FROM inv.documents WHERE company_id = p_company AND id = p_document AND NOT is_deleted FOR UPDATE;
    IF NOT FOUND OR d.doc_type <> 'AUDIT' THEN
        RAISE EXCEPTION 'the stock audit was not found' USING ERRCODE = 'no_data_found';
    END IF;
    IF d.status = 'PENDING_APPROVAL' THEN
        RETURN;
    END IF;
    IF d.status <> 'DRAFT' THEN
        RAISE EXCEPTION 'audit % is %, only an audit that is still being counted can be sent for approval', d.doc_no, d.status USING ERRCODE = 'check_violation';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM inv.stock_audit_scans s WHERE s.company_id = p_company AND s.document_id = d.id)
       AND NOT (v_include AND EXISTS (SELECT 1 FROM inv.stock_balances b WHERE b.company_id = p_company AND b.store_id = d.store_id AND b.qty_on_hand > 0)) THEN
        RAISE EXCEPTION 'count at least one piece before asking for approval' USING ERRCODE = 'check_violation';
    END IF;
    INSERT INTO inv.stock_audit_approval_events (company_id, document_id, store_id, event_type, includes_unscanned_items)
    VALUES (p_company, d.id, d.store_id, 'REQUESTED', v_include);
    UPDATE inv.documents SET status = 'PENDING_APPROVAL' WHERE company_id = p_company AND id = d.id;
END $$;
GRANT EXECUTE ON FUNCTION inv.request_stock_audit_approval(uuid, uuid, boolean) TO pos_app;

CREATE FUNCTION inv.send_back_stock_audit(p_company uuid, p_document uuid, p_reason text) RETURNS void
LANGUAGE plpgsql AS $$
DECLARE
    d inv.documents%ROWTYPE;
BEGIN
    PERFORM inv.ensure_permission(p_company, 'INVOICE.STOCK_AUDIT.APPROVE', 'Only the company owner can approve or send back a stock audit.');
    SELECT * INTO d FROM inv.documents WHERE company_id = p_company AND id = p_document AND NOT is_deleted FOR UPDATE;
    IF NOT FOUND OR d.doc_type <> 'AUDIT' THEN
        RAISE EXCEPTION 'the stock audit was not found' USING ERRCODE = 'no_data_found';
    END IF;
    IF d.status <> 'PENDING_APPROVAL' THEN
        RAISE EXCEPTION 'audit % is %, only an audit that waits for approval can be sent back', d.doc_no, d.status USING ERRCODE = 'check_violation';
    END IF;
    IF NULLIF(btrim(p_reason), '') IS NULL THEN
        RAISE EXCEPTION 'say why the audit is sent back' USING ERRCODE = 'check_violation';
    END IF;
    INSERT INTO inv.stock_audit_approval_events (company_id, document_id, store_id, event_type, note)
    VALUES (p_company, d.id, d.store_id, 'SENT_BACK', btrim(p_reason));
    UPDATE inv.documents SET status = 'DRAFT' WHERE company_id = p_company AND id = d.id;
END $$;
GRANT EXECUTE ON FUNCTION inv.send_back_stock_audit(uuid, uuid, text) TO pos_app;

CREATE OR REPLACE FUNCTION inv.post_stock_audit(p_company uuid, p_document uuid, p_include_unscanned boolean) RETURNS uuid
LANGUAGE plpgsql AS $$
DECLARE
    d          inv.documents%ROWTYPE;
    v_today    date;
    v_lines    jsonb;
    v_counted  integer;
    v_matched  integer;
    v_value    numeric;
    v_include  boolean := COALESCE(p_include_unscanned, false);
BEGIN
    PERFORM inv.ensure_permission(p_company, 'STOCK_AUDIT', 'You are not allowed to audit stock.');
    PERFORM inv.ensure_permission(p_company, 'INVOICE.STOCK_AUDIT.APPROVE', 'Only the company owner can approve a stock audit.');
    SELECT * INTO d FROM inv.documents WHERE company_id = p_company AND id = p_document AND NOT is_deleted FOR UPDATE;
    IF NOT FOUND OR d.doc_type <> 'AUDIT' THEN
        RAISE EXCEPTION 'the stock audit was not found' USING ERRCODE = 'no_data_found';
    END IF;
    IF d.status = 'POSTED' THEN
        RETURN d.id;
    END IF;
    IF d.status NOT IN ('DRAFT', 'PENDING_APPROVAL') THEN
        RAISE EXCEPTION 'audit % is %, only an audit that is being counted or waits for approval can be posted', d.doc_no, d.status USING ERRCODE = 'check_violation';
    END IF;
    -- the owner approves what was asked for: whether the sizes that were not scanned count as zero was chosen with the request
    IF d.status = 'PENDING_APPROVAL' THEN
        SELECT e.includes_unscanned_items INTO v_include FROM inv.stock_audit_approval_events e
         WHERE e.company_id = p_company AND e.document_id = d.id AND e.event_type = 'REQUESTED'
         ORDER BY e.created_at DESC, e.id DESC LIMIT 1;
    END IF;
    SELECT (now() AT TIME ZONE c.timezone)::date INTO v_today FROM platform.companies c WHERE c.id = p_company;

    -- lock the stock rows of everything this audit touches, in ascending size order, before reading the book quantities
    PERFORM 1 FROM inv.stock_balances b
     WHERE b.company_id = p_company AND b.store_id = d.store_id
       AND (b.variant_id IN (SELECT s.variant_id FROM inv.stock_audit_scans s WHERE s.company_id = p_company AND s.document_id = d.id)
            OR (v_include AND b.qty_on_hand > 0))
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
         WHERE v_include AND b.company_id = p_company AND b.store_id = d.store_id AND b.qty_on_hand > 0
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
    VALUES (p_company, d.id, d.store_id, 'AUDIT_ADJUSTMENT', v_counted, v_matched, v_include);
    INSERT INTO inv.stock_audit_approval_events (company_id, document_id, store_id, event_type, includes_unscanned_items)
    VALUES (p_company, d.id, d.store_id, 'APPROVED', v_include);
    UPDATE inv.documents SET status = 'POSTED', posted_at = now(), posted_by = core.current_user_id() WHERE company_id = p_company AND id = d.id;
    RETURN d.id;
END $$;

DELETE FROM sec.user_permissions u USING sec.users s
 WHERE s.company_id = u.company_id AND s.id = u.user_id AND s.role_code <> 'COMPANY_OWNER' AND u.permission_code = 'INVOICE.STOCK_AUDIT.APPROVE';
DELETE FROM sec.role_template_permissions WHERE permission_code = 'INVOICE.STOCK_AUDIT.APPROVE';
