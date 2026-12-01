-- 1516 Only the company owner exports (EFootwear.Domain OwnerOnlyPermissions). The owner holds every permission by role, so every export grant of
-- another user or of a role template is removed.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
DELETE FROM sec.user_permissions u USING sec.users s
 WHERE s.company_id = u.company_id AND s.id = u.user_id AND s.role_code <> 'COMPANY_OWNER' AND u.permission_code ~ '\.EXPORT$';
DELETE FROM sec.role_template_permissions WHERE permission_code ~ '\.EXPORT$';
