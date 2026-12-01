-- Rolls back 1515: the view and the function return. An earlier version of the API adds the permissions to the catalog again when it starts. Who held
-- them is not restored.
CREATE VIEW hr.v_salary_outstanding WITH (security_invoker = true) AS
SELECT l.company_id,
    l.store_id,
    l.period_month,
    l.staff_id,
    p.name AS employee_name,
    l.base_salary,
    l.commission_amount,
    l.incentive_amount,
    l.deduction_amount,
    l.net_pay,
    l.paid_amount,
    l.outstanding_amount,
    l.status
   FROM (hr.payroll_lines l
     JOIN contacts.staff p ON (((p.company_id = l.company_id) AND (p.id = l.staff_id))))
  WHERE (l.status <> 'CANCELLED'::text);
GRANT SELECT ON hr.v_salary_outstanding TO pos_app;

CREATE OR REPLACE FUNCTION rpt.commission_accrual(p_company uuid, p_from date, p_to date, p_store uuid DEFAULT NULL::uuid)
 RETURNS TABLE(out_employee_id uuid, out_employee text, out_status text, out_earned core.money, out_reversed core.money, out_net core.money, out_entries bigint)
 LANGUAGE plpgsql
 STABLE
AS $function$
BEGIN
    PERFORM sec.require_permission(p_company, core.current_user_id(), 'REPORT_VIEW');
    RETURN QUERY
    SELECT c.staff_id, p.name, c.status,
           COALESCE(SUM(c.commission_amount) FILTER (WHERE c.entry_type = 'EARN'), 0)::core.money,
           COALESCE(SUM(c.commission_amount) FILTER (WHERE c.entry_type = 'REVERSAL'), 0)::core.money,
           SUM(c.commission_amount)::core.money,
           COUNT(*)
      FROM hr.commission_entries c
      JOIN contacts.staff p ON p.company_id = c.company_id AND p.id = c.staff_id
     WHERE c.company_id = p_company AND c.sale_date BETWEEN p_from AND p_to
       AND (p_store IS NULL OR c.store_id = p_store)
     GROUP BY c.staff_id, p.name, c.status
     ORDER BY p.name, c.status;
END $function$
;
GRANT EXECUTE ON FUNCTION rpt.commission_accrual(uuid, date, date, uuid) TO pos_app;
