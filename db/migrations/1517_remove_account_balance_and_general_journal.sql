-- 1517 Two reports are removed: Account Balance and General Journal.
-- Their permissions go with their screens. No business data is touched.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
DELETE FROM sec.user_permissions WHERE permission_code ~ '^REPORTS\.(ACCOUNT_BALANCE|GENERAL_JOURNAL)\.';
DELETE FROM sec.role_template_permissions WHERE permission_code ~ '^REPORTS\.(ACCOUNT_BALANCE|GENERAL_JOURNAL)\.';
DELETE FROM sec.permissions WHERE code ~ '^REPORTS\.(ACCOUNT_BALANCE|GENERAL_JOURNAL)\.';
