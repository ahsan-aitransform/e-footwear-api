-- 1509: Cashiers manage the shopping bags of their stores like the store managers do (view, add and remove). New cashiers get this from the
-- role template; this gives it to the ones who already exist. Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
INSERT INTO sec.user_permissions (company_id, user_id, permission_code)
SELECT u.company_id, u.id, p.code
  FROM sec.users u CROSS JOIN sec.permissions p
 WHERE u.role_code = 'CASHIER_SALESMAN' AND p.code IN ('INVENTORY.SHOPPING_BAGS.VIEW', 'INVENTORY.SHOPPING_BAGS.ADD', 'INVENTORY.SHOPPING_BAGS.EDIT')
ON CONFLICT DO NOTHING;
