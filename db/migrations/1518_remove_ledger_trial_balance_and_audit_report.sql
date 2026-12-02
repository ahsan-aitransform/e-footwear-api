-- 1518 Three reports are removed: Account Ledger, Trial Balance and the Stock Audit Report (the Stock Audit screen itself stays).
-- Their permissions go with their screens. No business data is touched.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
DELETE FROM sec.user_permissions WHERE permission_code ~ '^REPORTS\.(ACCOUNT_LEDGER|TRIAL_BALANCE|STOCK_AUDIT_REPORT)\.';
DELETE FROM sec.role_template_permissions WHERE permission_code ~ '^REPORTS\.(ACCOUNT_LEDGER|TRIAL_BALANCE|STOCK_AUDIT_REPORT)\.';
DELETE FROM sec.permissions WHERE code ~ '^REPORTS\.(ACCOUNT_LEDGER|TRIAL_BALANCE|STOCK_AUDIT_REPORT)\.';
