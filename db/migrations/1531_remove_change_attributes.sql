-- 1531: the Change Attributes screen is removed, so its two permissions are removed too.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
DELETE FROM sec.user_permissions WHERE permission_code LIKE 'PRODUCTS.CHANGE\_ATTRIBUTES.%';
DELETE FROM sec.role_template_permissions WHERE permission_code LIKE 'PRODUCTS.CHANGE\_ATTRIBUTES.%';
DELETE FROM sec.permissions WHERE code LIKE 'PRODUCTS.CHANGE\_ATTRIBUTES.%';
