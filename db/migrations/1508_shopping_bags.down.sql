-- Down of 1508: the bag counts and their history are deleted.
DROP TRIGGER trg_restore_shopping_bags ON sales.invoices;
DROP FUNCTION inv.restore_shopping_bags();
DROP FUNCTION inv.post_shopping_bag_move(uuid, uuid, text, integer, uuid, text, uuid);
DROP TABLE inv.shopping_bag_movements;
DROP TABLE inv.shopping_bag_stock;
DELETE FROM sec.role_template_permissions WHERE permission_code LIKE 'INVENTORY.SHOPPING\_BAGS.%';
DELETE FROM sec.user_permissions WHERE permission_code LIKE 'INVENTORY.SHOPPING\_BAGS.%';
DELETE FROM sec.permissions WHERE code LIKE 'INVENTORY.SHOPPING\_BAGS.%';
