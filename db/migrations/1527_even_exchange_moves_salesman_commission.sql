-- 1527 An exchange with nothing more to pay by ANOTHER salesman moves the salesman's commission to that salesman: it is taken from the one who
-- sold the returned items and earned on the new ones. The manager's commission, and an exchange by the same salesman or none, stay as in 1526.
DROP FUNCTION hr.reverse_line_commission(sales.invoice_lines, uuid, date, numeric, boolean);

CREATE FUNCTION hr.reverse_line_commission(p_return sales.invoice_lines, p_line uuid, p_sale_date date, p_share numeric, p_is_last boolean,
                                           p_moved_roles text[] DEFAULT '{}')
RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    v_sale   uuid;
    v_net    numeric;
    v_total  numeric;
    o        record;
BEGIN
    INSERT INTO hr.commission_entries AS c (company_id, store_id, sale_date, invoice_id, invoice_line_id, line_sale_date,
        staff_id, plan_id, rule_id, entry_type, reverses_entry_id, calc_type, rate, fixed_amount,
        qty, base_amount, commission_amount, status)
    SELECT e.company_id, p_return.store_id, p_return.sale_date, p_return.invoice_id, p_return.id, p_return.sale_date,
           e.staff_id, e.plan_id, e.rule_id, 'REVERSAL', e.id, e.calc_type, e.rate, e.fixed_amount,
           -CASE WHEN p_is_last OR e.qty + t.qty <= round(e.qty * p_share, 3) THEN e.qty + t.qty ELSE round(e.qty * p_share, 3) END,
           -CASE WHEN p_is_last OR e.qty + t.qty <= round(e.qty * p_share, 3) THEN e.base_amount + t.base ELSE core.round_money(e.company_id, e.base_amount * p_share) END,
           -CASE WHEN p_is_last OR e.qty + t.qty <= round(e.qty * p_share, 3) THEN e.commission_amount + t.amount ELSE core.round_money(e.company_id, e.commission_amount * p_share) END,
           'PENDING'
      FROM hr.commission_entries e
      JOIN hr.commission_plans p ON p.company_id = e.company_id AND p.id = e.plan_id AND p.applies_to <> ALL (p_moved_roles)
     CROSS JOIN LATERAL (
           -- what was already taken back (negative), leaving out returns that were voided
           SELECT COALESCE(sum(r.qty), 0) AS qty, COALESCE(sum(r.base_amount), 0) AS base, COALESCE(sum(r.commission_amount), 0) AS amount
             FROM hr.commission_entries r
             JOIN sales.invoices i ON i.company_id = r.company_id AND i.id = r.invoice_id
            WHERE r.company_id = e.company_id AND r.reverses_entry_id = e.id AND i.status = 'POSTED') t
     WHERE e.company_id = p_return.company_id AND e.invoice_line_id = p_line AND e.line_sale_date = p_sale_date
       AND e.entry_type = 'EARN' AND e.status <> 'CANCELLED' AND e.qty + t.qty > 0
    ON CONFLICT (company_id, reverses_entry_id, invoice_line_id, line_sale_date) WHERE entry_type = 'REVERSAL'
    DO UPDATE SET qty = c.qty + excluded.qty, base_amount = c.base_amount + excluded.base_amount,
                  commission_amount = c.commission_amount + excluded.commission_amount;

    -- a line that came out of an even exchange carries the commission of the items it replaced
    SELECT invoice_id, net_amount INTO v_sale, v_net FROM sales.invoice_lines
     WHERE company_id = p_return.company_id AND id = p_line AND sale_date = p_sale_date AND doc_type = 'SALE';
    IF v_sale IS NULL OR NOT hr.is_even_exchange(p_return.company_id, v_sale) THEN
        RETURN;
    END IF;
    SELECT sum(net_amount) INTO v_total FROM sales.invoice_lines WHERE company_id = p_return.company_id AND invoice_id = v_sale;
    IF COALESCE(v_total, 0) = 0 THEN
        RETURN;
    END IF;
    p_is_last := p_is_last AND NOT EXISTS (SELECT 1 FROM sales.invoice_lines l
                                            WHERE l.company_id = p_return.company_id AND l.invoice_id = v_sale
                                              AND NOT hr.is_line_given_back(l.company_id, l.id, l.sale_date));
    -- a role whose commission that exchange moved to the new items is no longer carried by the replaced ones
    p_moved_roles := p_moved_roles || ARRAY(
        SELECT DISTINCT p.applies_to
          FROM sales.invoices s
          JOIN hr.commission_entries c ON c.company_id = s.company_id AND c.invoice_id = s.related_invoice_id AND c.entry_type = 'REVERSAL'
          JOIN hr.commission_plans p ON p.company_id = c.company_id AND p.id = c.plan_id
         WHERE s.company_id = p_return.company_id AND s.id = v_sale);
    FOR o IN
        SELECT l.id, l.sale_date, l.qty, sum(-r.qty) AS returned
          FROM sales.invoices s
          JOIN sales.invoice_lines r ON r.company_id = s.company_id AND r.invoice_id = s.related_invoice_id
          JOIN sales.invoice_lines l ON l.company_id = r.company_id AND l.id = r.original_line_id AND l.sale_date = r.original_line_sale_date
         WHERE s.company_id = p_return.company_id AND s.id = v_sale
         GROUP BY l.id, l.sale_date, l.qty
    LOOP
        PERFORM hr.reverse_line_commission(p_return, o.id, o.sale_date, p_share * (v_net / v_total) * (o.returned / o.qty),
                    p_is_last AND hr.is_line_given_back(p_return.company_id, o.id, o.sale_date), p_moved_roles);
    END LOOP;
END $$;

CREATE OR REPLACE FUNCTION hr.drop_even_exchange_commission(p_company uuid, p_return uuid, p_sale uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
DECLARE
    v_moved boolean;
BEGIN
    IF p_company IS DISTINCT FROM core.current_company_id() OR NOT hr.is_even_exchange(p_company, p_sale) THEN
        RETURN;
    END IF;
    -- another salesman than the one who sold the returned items: the salesman's commission moves to that salesman
    v_moved := EXISTS (SELECT 1 FROM sales.invoices s
                         JOIN sales.invoice_lines r ON r.company_id = s.company_id AND r.invoice_id = p_return
                        WHERE s.company_id = p_company AND s.id = p_sale AND r.salesman_staff_id <> s.salesman_staff_id);
    DELETE FROM hr.commission_entries c
     USING hr.commission_plans p
     WHERE p.company_id = c.company_id AND p.id = c.plan_id
       AND c.company_id = p_company AND c.invoice_id IN (p_return, p_sale) AND c.created_at = now()
       AND NOT (v_moved AND p.applies_to = 'SALESMAN');
END $$;

GRANT EXECUTE ON FUNCTION hr.reverse_line_commission(sales.invoice_lines, uuid, date, numeric, boolean, text[]) TO pos_app;
