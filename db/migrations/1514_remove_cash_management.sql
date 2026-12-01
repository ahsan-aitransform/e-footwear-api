-- 1514 Cash Management (Cash Calculator and View Cash Detail) is removed: its permissions go with its screens.
-- The saved cash counts (cash.cash_counts and their notes) are kept in the database. Customer promises and Cash and Bank Balances are not touched.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
DELETE FROM sec.user_permissions WHERE permission_code LIKE 'CASH\_MANAGEMENT.%' OR permission_code = 'CASH_COUNT';
DELETE FROM sec.role_template_permissions WHERE permission_code LIKE 'CASH\_MANAGEMENT.%' OR permission_code = 'CASH_COUNT';
DELETE FROM sec.permissions WHERE code LIKE 'CASH\_MANAGEMENT.%' OR code = 'CASH_COUNT';
