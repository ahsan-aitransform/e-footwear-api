-- Commission needs no approval: an entry is ready for the salary sheet as soon as the sale is posted.
-- The manager plan's minimum store sales, which approval used to check, is now checked when the salary sheet takes the entry.

CREATE FUNCTION hr.approve_new_commission_entry() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.status = 'PENDING' THEN
        NEW.status := 'APPROVED';
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER trg_commission_without_approval BEFORE INSERT ON hr.commission_entries
    FOR EACH ROW EXECUTE FUNCTION hr.approve_new_commission_entry();

-- A salesman's commission always counts; a manager's only when the store's sales of that month reach the plan's minimum.
CREATE FUNCTION hr.commission_meets_minimum(p_company uuid, p_store uuid, p_plan uuid, p_sale_date date)
RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT p.applies_to = 'SALESMAN' OR p.min_store_sales <= (
               SELECT COALESCE(SUM(l.net_amount), 0) FROM sales.invoice_lines l
                WHERE l.company_id = p_company AND l.store_id = p_store
                  AND l.sale_date >= date_trunc('month', p_sale_date)::date
                  AND l.sale_date < (date_trunc('month', p_sale_date) + interval '1 month')::date)
      FROM hr.commission_plans p
     WHERE p.company_id = p_company AND p.id = p_plan
$$;

GRANT EXECUTE ON FUNCTION hr.approve_new_commission_entry() TO pos_app;
GRANT EXECUTE ON FUNCTION hr.commission_meets_minimum(uuid, uuid, uuid, date) TO pos_app;

CREATE OR REPLACE FUNCTION hr.build_payroll_run(p_company uuid, p_store uuid, p_month date, p_user uuid)
 RETURNS uuid
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_run  hr.payroll_runs%ROWTYPE;
    v_from date := date_trunc('month', p_month)::date;
    v_to   date := (date_trunc('month', p_month) + interval '1 month - 1 day')::date;
BEGIN
    PERFORM sec.require_permission(p_company, p_user, 'PAYROLL_PREPARE');
    INSERT INTO hr.payroll_runs (company_id, store_id, period_month, created_by)
    VALUES (p_company, p_store, v_from, p_user)
    ON CONFLICT (company_id, store_id, period_month) DO NOTHING;
    SELECT * INTO v_run FROM hr.payroll_runs
     WHERE company_id = p_company AND store_id = p_store AND period_month = v_from FOR UPDATE;
    IF v_run.status <> 'DRAFT' THEN
        RAISE EXCEPTION 'payroll for % is %, only a DRAFT can be rebuilt', v_from, v_run.status
            USING ERRCODE = 'check_violation';
    END IF;
    -- Release the previous draft: cancel its lines and free the rows reserved by them.
    UPDATE hr.commission_entries SET payroll_line_id = NULL
     WHERE company_id = p_company AND payroll_line_id IN
           (SELECT id FROM hr.payroll_lines WHERE company_id = p_company AND payroll_run_id = v_run.id);
    UPDATE hr.payroll_adjustments SET payroll_line_id = NULL
     WHERE company_id = p_company AND payroll_line_id IN
           (SELECT id FROM hr.payroll_lines WHERE company_id = p_company AND payroll_run_id = v_run.id);
    UPDATE hr.payroll_lines SET status = 'CANCELLED'
     WHERE company_id = p_company AND payroll_run_id = v_run.id AND status <> 'CANCELLED';
    INSERT INTO hr.payroll_lines (company_id, payroll_run_id, store_id, staff_id, period_month,
        base_salary, total_sales, commission_amount, incentive_amount, deduction_amount, status, created_by)
    SELECT sp.company_id, v_run.id, p_store, sp.id, v_from,
        COALESCE((SELECT t.base_salary FROM hr.salary_terms t
                   WHERE t.company_id = sp.company_id AND t.staff_id = sp.id
                     AND t.effective_from <= v_to ORDER BY t.effective_from DESC LIMIT 1), sp.base_salary),
        COALESCE((SELECT SUM(l.net_amount) FROM sales.invoice_lines l
                   WHERE l.company_id = sp.company_id AND l.salesman_staff_id = sp.id
                     AND l.sale_date BETWEEN v_from AND v_to), 0),
        COALESCE((SELECT SUM(e.commission_amount) FROM hr.commission_entries e
                   WHERE e.company_id = sp.company_id AND e.staff_id = sp.id
                     AND e.status = 'APPROVED' AND e.payroll_line_id IS NULL
                      AND hr.commission_meets_minimum(e.company_id, e.store_id, e.plan_id, e.sale_date)
                     AND e.sale_date BETWEEN v_from AND v_to), 0),
        COALESCE((SELECT SUM(a.amount) FROM hr.payroll_adjustments a
                   WHERE a.company_id = sp.company_id AND a.staff_id = sp.id
                     AND a.period_month = v_from AND a.adjustment_type = 'INCENTIVE'
                     AND a.payroll_line_id IS NULL), 0),
        COALESCE((SELECT SUM(a.amount) FROM hr.payroll_adjustments a
                   WHERE a.company_id = sp.company_id AND a.staff_id = sp.id
                     AND a.period_month = v_from AND a.adjustment_type IN ('DEDUCTION','ADVANCE')
                     AND a.payroll_line_id IS NULL), 0),
        'DRAFT', p_user
      FROM contacts.staff sp
     WHERE sp.company_id = p_company AND sp.current_store_id = p_store
       AND (sp.left_on IS NULL OR sp.left_on >= v_from)
       AND (sp.joined_on IS NULL OR sp.joined_on <= v_to);
    -- Reserve the commission and adjustments that went into the new lines.
    UPDATE hr.commission_entries e SET payroll_line_id = pl.id
      FROM hr.payroll_lines pl
     WHERE pl.company_id = p_company AND pl.payroll_run_id = v_run.id AND pl.status = 'DRAFT'
       AND e.company_id = p_company AND e.staff_id = pl.staff_id
       AND e.status = 'APPROVED' AND e.payroll_line_id IS NULL
                      AND hr.commission_meets_minimum(e.company_id, e.store_id, e.plan_id, e.sale_date)
       AND e.sale_date BETWEEN v_from AND v_to;
    UPDATE hr.payroll_adjustments a SET payroll_line_id = pl.id
      FROM hr.payroll_lines pl
     WHERE pl.company_id = p_company AND pl.payroll_run_id = v_run.id AND pl.status = 'DRAFT'
       AND a.company_id = p_company AND a.staff_id = pl.staff_id
       AND a.period_month = v_from AND a.payroll_line_id IS NULL;
    RETURN v_run.id;
END $function$;

-- what was still waiting for approval goes to salary too
UPDATE hr.commission_entries SET status = 'APPROVED' WHERE status = 'PENDING';

DROP FUNCTION hr.approve_commissions(uuid, uuid, date, date, uuid);
