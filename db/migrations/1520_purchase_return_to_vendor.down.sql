-- Roll back 1520: the function and the two columns. Purchase returns already posted lose their note and transaction id (their stock and journal stay).
DROP FUNCTION IF EXISTS purch.post_purchase_return(uuid, uuid, uuid, date, uuid, text, text, jsonb);
DROP INDEX IF EXISTS purch.ux_purch_invoices_client_transaction;
ALTER TABLE purch.invoices DROP COLUMN IF EXISTS client_transaction_id;
ALTER TABLE purch.invoices DROP COLUMN IF EXISTS note;
