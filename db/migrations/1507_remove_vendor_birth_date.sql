-- 1507_remove_vendor_birth_date
-- A vendor has no birth date any more: New Vendor does not ask for it and nothing reads it. Dates saved earlier are deleted with the column.
-- Customers and staff keep theirs.
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
ALTER TABLE contacts.vendors
    DROP COLUMN birth_date;
