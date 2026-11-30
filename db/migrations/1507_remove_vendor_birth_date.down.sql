-- Rolls back 1507_remove_vendor_birth_date. The column comes back empty; the dates it held are not restored.
ALTER TABLE contacts.vendors
    ADD COLUMN birth_date date;
