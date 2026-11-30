-- Down of 1509: takes the Shopping Bags permissions from the cashiers again.
DELETE FROM sec.user_permissions up USING sec.users u
 WHERE u.company_id = up.company_id AND u.id = up.user_id AND u.role_code = 'CASHIER_SALESMAN'
   AND up.permission_code IN ('INVENTORY.SHOPPING_BAGS.VIEW', 'INVENTORY.SHOPPING_BAGS.ADD', 'INVENTORY.SHOPPING_BAGS.EDIT');
