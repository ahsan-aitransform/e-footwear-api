-- Rolls back 1512: takes the view of Products Stock with Sizes on Multiple Stores away from everyone but the owner again.
DELETE FROM sec.user_permissions u USING sec.users s
 WHERE s.company_id = u.company_id AND s.id = u.user_id AND s.role_code IN ('CASHIER_SALESMAN', 'STORE_MANAGER')
   AND u.permission_code = 'PRODUCTS.PRODUCTS_STOCK_WITH_SIZES_ON_MULTIPLE_STORES.VIEW';
