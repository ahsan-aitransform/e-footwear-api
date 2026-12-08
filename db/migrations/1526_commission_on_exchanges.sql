-- 1526 Commission on exchanges.
--   * Returning part of a line takes back the commission of the returned pieces only (it took back the whole line).
--   * An exchange with nothing more to pay leaves the commission as it was: the new items are not a new sale. Returning one of those
--     new items later takes back the commission of the items it replaced.
--   * Voiding a return gives its commission back.

-- one reversal of an entry per returning line, so an entry can be taken back piece by piece
DROP INDEX hr.ux_comm_reverse_once;
CREATE UNIQUE INDEX ux_comm_reverse_once ON hr.commission_entries (company_id, reverses_entry_id, invoice_line_id, line_sale_date)
    WHERE entry_type = 'REVERSAL';

-- true for either half of a posted exchange in which the new items cost exactly as much as the returned ones
CREATE FUNCTION hr.is_even_exchange(p_company uuid, p_invoice uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT EXISTS (SELECT 1 FROM sales.invoices a
                     JOIN sales.invoices b ON b.company_id = a.company_id AND b.id = a.related_invoice_id
                    WHERE a.company_id = p_company AND a.id = p_invoice AND a.net_amount = -b.net_amount)
$$;

-- true when nothing of a sold line still carries commission: every piece came back, other than through an even exchange
CREATE FUNCTION hr.is_line_given_back(p_company uuid, p_line uuid, p_sale_date date) RETURNS boolean LANGUAGE sql VOLATILE AS $$
    SELECT l.qty <= COALESCE((SELECT sum(-r.qty) FROM sales.invoice_lines r
                                JOIN sales.invoices i ON i.company_id = r.company_id AND i.id = r.invoice_id
                               WHERE r.company_id = p_company AND r.original_line_id = p_line AND r.original_line_sale_date = p_sale_date
                                 AND i.status = 'POSTED' AND NOT hr.is_even_exchange(p_company, i.id)), 0)
      FROM sales.invoice_lines l
     WHERE l.company_id = p_company AND l.id = p_line AND l.sale_date = p_sale_date
$$;

-- Takes back the share p_share of the commission of a sold line, for the return line p_return. p_is_last takes whatever is left.
CREATE FUNCTION hr.reverse_line_commission(p_return sales.invoice_lines, p_line uuid, p_sale_date date, p_share numeric, p_is_last boolean)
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
           -CASE WHEN p_is_last THEN e.qty + t.qty ELSE round(e.qty * p_share, 3) END,
           -CASE WHEN p_is_last THEN e.base_amount + t.base ELSE core.round_money(e.company_id, e.base_amount * p_share) END,
           -CASE WHEN p_is_last THEN e.commission_amount + t.amount ELSE core.round_money(e.company_id, e.commission_amount * p_share) END,
           'PENDING'
      FROM hr.commission_entries e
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
    FOR o IN
        SELECT l.id, l.sale_date, l.qty, sum(-r.qty) AS returned
          FROM sales.invoices s
          JOIN sales.invoice_lines r ON r.company_id = s.company_id AND r.invoice_id = s.related_invoice_id
          JOIN sales.invoice_lines l ON l.company_id = r.company_id AND l.id = r.original_line_id AND l.sale_date = r.original_line_sale_date
         WHERE s.company_id = p_return.company_id AND s.id = v_sale
         GROUP BY l.id, l.sale_date, l.qty
    LOOP
        PERFORM hr.reverse_line_commission(p_return, o.id, o.sale_date, p_share * (v_net / v_total) * (o.returned / o.qty),
                    p_is_last AND hr.is_line_given_back(p_return.company_id, o.id, o.sale_date));
    END LOOP;
END $$;

-- The application cannot delete commission entries. This removes only what the even exchange being posted has just written.
CREATE FUNCTION hr.drop_even_exchange_commission(p_company uuid, p_return uuid, p_sale uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
BEGIN
    IF p_company IS DISTINCT FROM core.current_company_id() OR NOT hr.is_even_exchange(p_company, p_sale) THEN
        RETURN;
    END IF;
    DELETE FROM hr.commission_entries
     WHERE company_id = p_company AND invoice_id IN (p_return, p_sale) AND created_at = now();
END $$;

CREATE OR REPLACE FUNCTION hr.accrue_line_commission()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_cand     record;
    v_plan     hr.commission_plans%ROWTYPE;
    v_rule     hr.commission_rules%ROWTYPE;
    v_base     numeric;
    v_comm     numeric;
    v_calc     text;
    v_rate     numeric;
    v_fixed    numeric;
    v_min      numeric;
BEGIN
    IF NEW.doc_type = 'RETURN' THEN
        -- only the returned part of the line loses its commission
        PERFORM hr.reverse_line_commission(NEW, NEW.original_line_id, NEW.original_line_sale_date,
                    -NEW.qty / l.qty, hr.is_line_given_back(NEW.company_id, l.id, l.sale_date))
           FROM sales.invoice_lines l
          WHERE l.company_id = NEW.company_id AND l.id = NEW.original_line_id AND l.sale_date = NEW.original_line_sale_date;
        RETURN NULL;
    END IF;
    FOR v_cand IN
        SELECT NEW.salesman_staff_id AS emp, 'SALESMAN'::text AS role
         WHERE NEW.salesman_staff_id IS NOT NULL
        UNION ALL
        SELECT sp.id, 'MANAGER'::text
          FROM contacts.staff sp
         WHERE sp.company_id = NEW.company_id AND sp.is_manager AND sp.current_store_id = NEW.store_id
           AND (sp.left_on IS NULL OR sp.left_on >= NEW.sale_date)
    LOOP
        SELECT p.* INTO v_plan
          FROM hr.commission_plans p
         WHERE p.company_id = NEW.company_id AND p.is_active AND NOT p.is_deleted
           AND p.applies_to = v_cand.role
           AND p.valid_from <= NEW.sale_date AND (p.valid_to IS NULL OR p.valid_to >= NEW.sale_date)
           AND (p.store_id IS NULL OR p.store_id = NEW.store_id)
           AND (NOT EXISTS (SELECT 1 FROM hr.commission_plan_members m
                             WHERE m.company_id = p.company_id AND m.plan_id = p.id)
                OR EXISTS (SELECT 1 FROM hr.commission_plan_members m
                            WHERE m.company_id = p.company_id AND m.plan_id = p.id
                              AND m.staff_id = v_cand.emp))
         ORDER BY EXISTS (SELECT 1 FROM hr.commission_plan_members m
                           WHERE m.company_id = p.company_id AND m.plan_id = p.id) DESC,
                  p.valid_from DESC, p.id DESC
         LIMIT 1;
        IF NOT FOUND THEN
            CONTINUE;
        END IF;
        SELECT r.* INTO v_rule
          FROM hr.commission_rules r
         WHERE r.company_id = NEW.company_id AND r.plan_id = v_plan.id
           AND r.valid_from <= NEW.sale_date AND (r.valid_to IS NULL OR r.valid_to >= NEW.sale_date)
           AND ((r.rule_scope = 'PRODUCT'    AND r.product_id = NEW.product_id)
             OR (r.rule_scope = 'CATEGORY'   AND r.category_id = NEW.category_id)
             OR (r.rule_scope = 'PRICE_BAND' AND r.price_band_id = NEW.price_band_id))
         ORDER BY CASE r.rule_scope WHEN 'PRODUCT' THEN 1 WHEN 'CATEGORY' THEN 2 ELSE 3 END,
                  r.priority DESC, r.id
         LIMIT 1;
        IF v_plan.basis = 'GROSS_MARGIN' THEN
            v_base := NEW.net_amount - NEW.cost_amount;
        ELSE
            v_base := NEW.net_amount;
        END IF;
        IF v_rule.id IS NOT NULL THEN
            v_calc := v_rule.calc_type; v_rate := v_rule.rate; v_fixed := v_rule.fixed_amount;
            v_min  := v_rule.min_line_amount;
        ELSE
            v_calc := v_plan.calc_type; v_rate := v_plan.default_rate; v_fixed := v_plan.default_fixed;
            v_min  := 0;
        END IF;
        IF v_base < v_min THEN
            CONTINUE;
        END IF;
        IF v_calc = 'PERCENT' THEN
            v_comm := core.round_money(NEW.company_id, v_base * v_rate / 100);
        ELSE
            v_comm := core.round_money(NEW.company_id, NEW.qty * v_fixed);
        END IF;
        INSERT INTO hr.commission_entries (company_id, store_id, sale_date, invoice_id, invoice_line_id, line_sale_date,
            staff_id, plan_id, rule_id, entry_type, calc_type, rate, fixed_amount,
            qty, base_amount, commission_amount, status)
        VALUES (NEW.company_id, NEW.store_id, NEW.sale_date, NEW.invoice_id, NEW.id, NEW.sale_date,
            v_cand.emp, v_plan.id, v_rule.id, 'EARN', v_calc,
            CASE WHEN v_calc = 'PERCENT' THEN v_rate END,
            CASE WHEN v_calc = 'FIXED_PER_PIECE' THEN v_fixed END,
            NEW.qty, v_base, v_comm, 'PENDING');
    END LOOP;
    RETURN NULL;
END $function$;

-- a voided sale loses what is left of its commission; a voided return gives back what it took
CREATE OR REPLACE FUNCTION hr.reverse_invoice_commission() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.doc_type = 'RETURN' THEN
        INSERT INTO hr.commission_entries (company_id, store_id, sale_date, invoice_id, invoice_line_id, line_sale_date,
            staff_id, plan_id, rule_id, entry_type, calc_type, rate, fixed_amount, qty, base_amount, commission_amount, status)
        SELECT DISTINCT ON (r.invoice_line_id, r.staff_id, r.plan_id)
               r.company_id, r.store_id, NEW.sale_date, r.invoice_id, r.invoice_line_id, r.line_sale_date,
               r.staff_id, r.plan_id, r.rule_id, 'EARN', r.calc_type, r.rate, r.fixed_amount,
               -sum(r.qty) OVER w, -sum(r.base_amount) OVER w, -sum(r.commission_amount) OVER w, 'PENDING'
          FROM hr.commission_entries r
         WHERE r.company_id = NEW.company_id AND r.invoice_id = NEW.id AND r.entry_type = 'REVERSAL'
        WINDOW w AS (PARTITION BY r.invoice_line_id, r.staff_id, r.plan_id)
         ORDER BY r.invoice_line_id, r.staff_id, r.plan_id;
        RETURN NULL;
    END IF;
    INSERT INTO hr.commission_entries (company_id, store_id, sale_date, invoice_id, invoice_line_id, line_sale_date,
        staff_id, plan_id, rule_id, entry_type, reverses_entry_id, calc_type, rate, fixed_amount,
        qty, base_amount, commission_amount, status)
    SELECT e.company_id, e.store_id, NEW.sale_date, e.invoice_id, e.invoice_line_id, e.line_sale_date,
           e.staff_id, e.plan_id, e.rule_id, 'REVERSAL', e.id, e.calc_type, e.rate, e.fixed_amount,
           -(e.qty + t.qty), -(e.base_amount + t.base), -(e.commission_amount + t.amount), 'PENDING'
      FROM hr.commission_entries e
     CROSS JOIN LATERAL (
           SELECT COALESCE(sum(r.qty), 0) AS qty, COALESCE(sum(r.base_amount), 0) AS base, COALESCE(sum(r.commission_amount), 0) AS amount
             FROM hr.commission_entries r
             JOIN sales.invoices i ON i.company_id = r.company_id AND i.id = r.invoice_id
            WHERE r.company_id = e.company_id AND r.reverses_entry_id = e.id AND i.status = 'POSTED') t
     WHERE e.company_id = NEW.company_id AND e.invoice_id = NEW.id
       AND e.entry_type = 'EARN' AND e.status <> 'CANCELLED' AND e.qty + t.qty > 0;
    RETURN NULL;
END $$;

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
    SELECT id INTO v_walkin FROM contacts.customers WHERE company_id = p_company AND is_walk_in AND NOT is_deleted;
    v_customer := p_customer;
    IF v_customer IS NULL THEN
        IF v_walkin IS NULL THEN
            RAISE EXCEPTION 'the Cash Sale customer of this company is missing: choose a customer for the exchange' USING ERRCODE = 'check_violation';
        END IF;
        v_customer := v_walkin;
    END IF;
    v_return := sales.post_return_invoice(p_company, p_store, p_date, md5(p_client_transaction::text || ':return')::uuid, v_customer,
                                          p_description, p_return_lines, p_device, p_customer IS NULL);
    SELECT -net_amount INTO v_return_net FROM sales.invoices WHERE company_id = p_company AND id = v_return;
    v_sale := sales.post_sale_invoice(p_company, p_store, p_date, p_client_transaction, v_customer, p_salesman, p_walkin_name, p_walkin_mobile, p_device,
                                      p_description, p_sale_lines, p_payments, p_change,
                                      'INVOICE.EXCHANGE_INVOICE.CHANGE_SELLING_PRICE', 'INVOICE.EXCHANGE_INVOICE.GIVE_DISCOUNT',
                                      NULL, NULL, v_return_net);
    UPDATE sales.invoices SET related_invoice_id = v_sale   WHERE company_id = p_company AND id = v_return AND related_invoice_id IS NULL;
    UPDATE sales.invoices SET related_invoice_id = v_return WHERE company_id = p_company AND id = v_sale   AND related_invoice_id IS NULL;
    -- No money is given back and nothing is owed to the customer: the new items cost at least as much as the returned ones and the
    -- customer pays the difference.
    SELECT credit_amount INTO v_sale_credit FROM sales.invoices WHERE company_id = p_company AND id = v_sale;
    IF v_sale_credit <> v_return_net THEN
        RAISE EXCEPTION 'An exchange gives no money back: the new items must cost at least as much as the returned items (%), and the customer pays the difference.', v_return_net
            USING ERRCODE = 'check_violation';
    END IF;
    -- An even exchange (nothing more to pay) is not a new sale: whoever earned commission on the returned items keeps it.
    IF (SELECT net_amount FROM sales.invoices WHERE company_id = p_company AND id = v_sale) = v_return_net THEN
        PERFORM hr.drop_even_exchange_commission(p_company, v_return, v_sale);
    END IF;
    RETURN QUERY SELECT v_return, v_sale;
END $function$;

GRANT EXECUTE ON FUNCTION hr.is_even_exchange(uuid, uuid), hr.is_line_given_back(uuid, uuid, date),
    hr.reverse_line_commission(sales.invoice_lines, uuid, date, numeric, boolean) TO pos_app;
REVOKE ALL ON FUNCTION hr.drop_even_exchange_commission(uuid, uuid, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION hr.drop_even_exchange_commission(uuid, uuid, uuid) TO pos_app;
