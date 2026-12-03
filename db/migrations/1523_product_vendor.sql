-- 1523: every product has exactly one vendor. Existing products take the vendor of their latest posted purchase bill, or else one of the
-- company's vendors picked at random; a company with products and no vendor gets "Unassigned Vendor".
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.
ALTER TABLE catalog.products ADD COLUMN vendor_id uuid;

INSERT INTO contacts.vendors (company_id, code, name)
SELECT c.company_id, contacts.next_code(c.company_id), 'Unassigned Vendor'
  FROM (SELECT DISTINCT company_id FROM catalog.products) c
 WHERE NOT EXISTS (SELECT 1 FROM contacts.vendors v WHERE v.company_id = c.company_id AND NOT v.is_deleted);

UPDATE catalog.products p
   SET vendor_id = coalesce(
           (SELECT pi.vendor_id
              FROM purch.invoice_lines pl
              JOIN purch.invoices pi ON pi.company_id = pl.company_id AND pi.id = pl.invoice_id
              JOIN catalog.variants v ON v.company_id = pl.company_id AND v.id = pl.variant_id
             WHERE pl.company_id = p.company_id AND v.product_id = p.id AND pi.doc_type = 'PURCHASE' AND pi.status = 'POSTED'
             ORDER BY pi.bill_date DESC, pi.created_at DESC LIMIT 1),
           (SELECT vn.id FROM contacts.vendors vn
             WHERE vn.company_id = p.company_id AND NOT vn.is_deleted
             ORDER BY (vn.status = 'ACTIVE') DESC, random(), p.id LIMIT 1));

ALTER TABLE catalog.products ALTER COLUMN vendor_id SET NOT NULL;
ALTER TABLE catalog.products ADD CONSTRAINT products_vendor_fkey FOREIGN KEY (company_id, vendor_id) REFERENCES contacts.vendors (company_id, id);
CREATE INDEX ix_products_vendor ON catalog.products (company_id, vendor_id);
