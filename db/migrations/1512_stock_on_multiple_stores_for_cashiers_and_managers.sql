-- 1512: Cashiers and store managers may look at Products Stock with Sizes on Multiple Stores (view only; printing and exporting it stay the
-- owner's). New users get it from the role template; this gives it to the ones who already exist.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
INSERT INTO sec.user_permissions (company_id, user_id, permission_code)
SELECT u.company_id, u.id, p.code
  FROM sec.users u CROSS JOIN sec.permissions p
 WHERE u.role_code IN ('CASHIER_SALESMAN', 'STORE_MANAGER')
   AND p.code = 'PRODUCTS.PRODUCTS_STOCK_WITH_SIZES_ON_MULTIPLE_STORES.VIEW'
ON CONFLICT DO NOTHING;
