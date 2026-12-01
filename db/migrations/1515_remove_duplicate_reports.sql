-- 1515 Four reports are removed: Detail Trial Balance, Stock Transfer Summary, Salary Outstanding and Commission Accrual and Payment.
-- Their permissions go with their screens, and so do the view and the function that only served them. No business data is touched.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
DELETE FROM sec.user_permissions WHERE permission_code ~ '^REPORTS\.(DETAIL_TRIAL_BALANCE|STOCK_TRANSFER_SUMMARY|SALARY_OUTSTANDING_REPORT|COMMISSION_ACCRUAL_AND_PAYMENT_REPORT)\.';
DELETE FROM sec.role_template_permissions WHERE permission_code ~ '^REPORTS\.(DETAIL_TRIAL_BALANCE|STOCK_TRANSFER_SUMMARY|SALARY_OUTSTANDING_REPORT|COMMISSION_ACCRUAL_AND_PAYMENT_REPORT)\.';
DELETE FROM sec.permissions WHERE code ~ '^REPORTS\.(DETAIL_TRIAL_BALANCE|STOCK_TRANSFER_SUMMARY|SALARY_OUTSTANDING_REPORT|COMMISSION_ACCRUAL_AND_PAYMENT_REPORT)\.';

DROP VIEW hr.v_salary_outstanding;
DROP FUNCTION rpt.commission_accrual(uuid, date, date, uuid);
