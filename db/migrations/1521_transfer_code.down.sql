DROP TRIGGER trg_transfer_code ON inv.transfers;
DROP FUNCTION inv.assign_transfer_code();
ALTER TABLE inv.transfers DROP CONSTRAINT transfers_code_key;
ALTER TABLE inv.transfers DROP COLUMN transfer_code;
ALTER TABLE inv.transfers DROP COLUMN route_no;
