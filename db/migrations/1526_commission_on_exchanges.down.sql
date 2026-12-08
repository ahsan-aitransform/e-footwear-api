-- Down of 1526. The one-reversal-per-entry index cannot come back once an entry has been taken back in two parts.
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
        INSERT INTO hr.commission_entries (company_id, store_id, sale_date, invoice_id, invoice_line_id, line_sale_date,
            staff_id, plan_id, rule_id, entry_type, reverses_entry_id, calc_type, rate, fixed_amount,
            qty, base_amount, commission_amount, status)
        SELECT e.company_id, NEW.store_id, NEW.sale_date, NEW.invoice_id, NEW.id, NEW.sale_date,
               e.staff_id, e.plan_id, e.rule_id, 'REVERSAL', e.id, e.calc_type, e.rate, e.fixed_amount,
               -e.qty, -e.base_amount, -e.commission_amount, 'PENDING'
          FROM hr.commission_entries e
         WHERE e.company_id = NEW.company_id
           AND e.invoice_line_id = NEW.original_line_id AND e.line_sale_date = NEW.original_line_sale_date
           AND e.entry_type = 'EARN' AND e.status <> 'CANCELLED'
           AND NOT EXISTS (SELECT 1 FROM hr.commission_entries r
                            WHERE r.company_id = e.company_id AND r.reverses_entry_id = e.id);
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

CREATE OR REPLACE FUNCTION hr.reverse_invoice_commission()
 RETURNS trigger
 LANGUAGE plpgsql
AS $function$
BEGIN
    INSERT INTO hr.commission_entries (company_id, store_id, sale_date, invoice_id, invoice_line_id, line_sale_date,
        staff_id, plan_id, rule_id, entry_type, reverses_entry_id, calc_type, rate, fixed_amount,
        qty, base_amount, commission_amount, status)
    SELECT e.company_id, e.store_id, NEW.sale_date, e.invoice_id, e.invoice_line_id, e.line_sale_date,
           e.staff_id, e.plan_id, e.rule_id, 'REVERSAL', e.id, e.calc_type, e.rate, e.fixed_amount,
           -e.qty, -e.base_amount, -e.commission_amount, 'PENDING'
      FROM hr.commission_entries e
     WHERE e.company_id = NEW.company_id AND e.invoice_id = NEW.id
       AND e.entry_type = 'EARN' AND e.status <> 'CANCELLED'
       AND NOT EXISTS (SELECT 1 FROM hr.commission_entries r
                        WHERE r.company_id = e.company_id AND r.reverses_entry_id = e.id);
    RETURN NULL;
END $function$;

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
    RETURN QUERY SELECT v_return, v_sale;
END $function$;

DROP FUNCTION hr.drop_even_exchange_commission(uuid, uuid, uuid);
DROP FUNCTION hr.reverse_line_commission(sales.invoice_lines, uuid, date, numeric, boolean);
DROP FUNCTION hr.is_line_given_back(uuid, uuid, date);
DROP FUNCTION hr.is_even_exchange(uuid, uuid);
DROP INDEX hr.ux_comm_reverse_once;
CREATE UNIQUE INDEX ux_comm_reverse_once ON hr.commission_entries (company_id, reverses_entry_id) WHERE entry_type = 'REVERSAL';
