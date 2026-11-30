-- 1508 Shopping bags: the free bag handed out with a sale. It is not a product: no price, no barcode, no accounting. There is one kind of bag,
-- counted in whole pieces per store. Stock is added or removed by the owner and the store managers, and taken out by a New Sale in the same
-- transaction as the invoice. Bags are never returned by a customer; only voiding the invoice (the sale did not happen) puts them back.
--
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.

CREATE TABLE inv.shopping_bag_stock (
    company_id       uuid NOT NULL REFERENCES platform.companies(id),
    store_id         uuid NOT NULL,
    quantity_on_hand integer NOT NULL DEFAULT 0 CHECK (quantity_on_hand >= 0),
    updated_at       timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (company_id, store_id),
    FOREIGN KEY (company_id, store_id) REFERENCES core.stores(company_id, id)
);

CREATE TABLE inv.shopping_bag_movements (
    company_id            uuid NOT NULL REFERENCES platform.companies(id),
    id                    uuid NOT NULL DEFAULT uuidv7(),
    store_id              uuid NOT NULL,
    movement_type         text NOT NULL CHECK (movement_type IN ('ADDED', 'REMOVED', 'SALE', 'SALE_VOID')),
    quantity              integer NOT NULL,
    balance_after         integer NOT NULL CHECK (balance_after >= 0),
    invoice_id            uuid,
    note                  text,
    client_transaction_id uuid,
    created_at            timestamptz NOT NULL DEFAULT now(),
    created_by            uuid DEFAULT core.current_user_id(),
    PRIMARY KEY (company_id, id),
    FOREIGN KEY (company_id, store_id)   REFERENCES core.stores(company_id, id),
    FOREIGN KEY (company_id, invoice_id) REFERENCES sales.invoices(company_id, id),
    CHECK ((movement_type IN ('SALE', 'SALE_VOID')) = (invoice_id IS NOT NULL)),
    CHECK ((movement_type IN ('ADDED', 'SALE_VOID') AND quantity > 0) OR (movement_type IN ('REMOVED', 'SALE') AND quantity < 0))
);
CREATE UNIQUE INDEX ux_shopping_bag_movements_invoice ON inv.shopping_bag_movements (company_id, invoice_id, movement_type) WHERE invoice_id IS NOT NULL;
CREATE UNIQUE INDEX ux_shopping_bag_movements_client ON inv.shopping_bag_movements (company_id, client_transaction_id) WHERE client_transaction_id IS NOT NULL;
CREATE INDEX ix_shopping_bag_movements_store ON inv.shopping_bag_movements (company_id, store_id, created_at DESC);

CREATE TRIGGER trg_no_change BEFORE UPDATE OR DELETE ON inv.shopping_bag_movements
    FOR EACH ROW EXECUTE FUNCTION core.forbid_update_delete();

SELECT core.enable_rls('inv.shopping_bag_stock'::regclass, true);
SELECT core.enable_rls('inv.shopping_bag_movements'::regclass, true);
GRANT SELECT, INSERT, UPDATE ON inv.shopping_bag_stock TO pos_app;
GRANT SELECT, INSERT ON inv.shopping_bag_movements TO pos_app;

-- The ONLY way the bag count of a store changes. Returns the bags left. The quantity is signed: positive puts bags in, negative takes them out.
CREATE FUNCTION inv.post_shopping_bag_move(p_company uuid, p_store uuid, p_type text, p_quantity integer, p_invoice uuid DEFAULT NULL,
                                           p_note text DEFAULT NULL, p_client_transaction uuid DEFAULT NULL)
RETURNS integer LANGUAGE plpgsql AS $$
DECLARE
    v_balance integer;
BEGIN
    IF p_store IS NULL OR p_store = '00000000-0000-0000-0000-000000000000'::uuid THEN
        RAISE EXCEPTION 'choose the store of the shopping bags' USING ERRCODE = 'check_violation';
    END IF;
    -- a repeated stock change (same client transaction id) answers with what the first one left
    IF p_client_transaction IS NOT NULL THEN
        PERFORM pg_advisory_xact_lock(hashtextextended('inv.shopping_bags:' || p_client_transaction::text, 0));
        SELECT balance_after INTO v_balance FROM inv.shopping_bag_movements
         WHERE company_id = p_company AND client_transaction_id = p_client_transaction;
        IF FOUND THEN
            RETURN v_balance;
        END IF;
    END IF;
    -- a repeated sale gets the invoice that already exists (created by an earlier transaction): its bags were settled then
    IF p_type = 'SALE' AND NOT EXISTS (SELECT 1 FROM sales.invoices WHERE company_id = p_company AND id = p_invoice AND created_at = now()) THEN
        RETURN COALESCE((SELECT quantity_on_hand FROM inv.shopping_bag_stock WHERE company_id = p_company AND store_id = p_store), 0);
    END IF;
    INSERT INTO inv.shopping_bag_stock (company_id, store_id) VALUES (p_company, p_store) ON CONFLICT DO NOTHING;
    UPDATE inv.shopping_bag_stock SET quantity_on_hand = quantity_on_hand + p_quantity, updated_at = now()
     WHERE company_id = p_company AND store_id = p_store AND quantity_on_hand + p_quantity >= 0
    RETURNING quantity_on_hand INTO v_balance;
    IF NOT FOUND THEN
        SELECT quantity_on_hand INTO v_balance FROM inv.shopping_bag_stock WHERE company_id = p_company AND store_id = p_store;
        RAISE EXCEPTION 'Not enough shopping bags: % in stock, % needed.', v_balance, -p_quantity USING ERRCODE = 'check_violation';
    END IF;
    INSERT INTO inv.shopping_bag_movements (company_id, store_id, movement_type, quantity, balance_after, invoice_id, note, client_transaction_id)
    VALUES (p_company, p_store, p_type, p_quantity, v_balance, p_invoice, NULLIF(btrim(p_note), ''), p_client_transaction);
    RETURN v_balance;
END $$;
GRANT EXECUTE ON FUNCTION inv.post_shopping_bag_move(uuid, uuid, text, integer, uuid, text, uuid) TO pos_app;

-- Voiding an invoice, by any route, puts its bags back.
CREATE FUNCTION inv.restore_shopping_bags() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    v_taken integer;
BEGIN
    SELECT -quantity INTO v_taken FROM inv.shopping_bag_movements
     WHERE company_id = NEW.company_id AND invoice_id = NEW.id AND movement_type = 'SALE';
    IF FOUND THEN
        PERFORM inv.post_shopping_bag_move(NEW.company_id, NEW.store_id, 'SALE_VOID', v_taken, NEW.id);
    END IF;
    RETURN NULL;
END $$;

CREATE TRIGGER trg_restore_shopping_bags AFTER UPDATE OF status ON sales.invoices
    FOR EACH ROW WHEN (NEW.status = 'VOID' AND OLD.status <> 'VOID') EXECUTE FUNCTION inv.restore_shopping_bags();

-- The permissions of the Shopping Bags screen. The application keeps the catalog current when it starts; the rows are made here so the store
-- managers who already exist can be given them (new ones get them from the role template, the owner holds every permission).
INSERT INTO sec.permissions (code, description, module_code, screen_code, action_code, sort_order)
VALUES ('INVENTORY.SHOPPING_BAGS.VIEW', 'Shopping Bags: View', 'INVENTORY', 'SHOPPING_BAGS', 'VIEW', 0),
       ('INVENTORY.SHOPPING_BAGS.ADD',  'Shopping Bags: Add',  'INVENTORY', 'SHOPPING_BAGS', 'ADD', 0),
       ('INVENTORY.SHOPPING_BAGS.EDIT', 'Shopping Bags: Edit', 'INVENTORY', 'SHOPPING_BAGS', 'EDIT', 0)
ON CONFLICT (code) DO NOTHING;

INSERT INTO sec.user_permissions (company_id, user_id, permission_code)
SELECT u.company_id, u.id, p.code
  FROM sec.users u CROSS JOIN sec.permissions p
 WHERE u.role_code = 'STORE_MANAGER' AND p.code IN ('INVENTORY.SHOPPING_BAGS.VIEW', 'INVENTORY.SHOPPING_BAGS.ADD', 'INVENTORY.SHOPPING_BAGS.EDIT')
ON CONFLICT DO NOTHING;
