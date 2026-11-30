-- 1511 Goods come back only in an exchange, and no money is given back.
--
--  * An exchange is refused when the new items cost less than the returned ones, for every customer. The difference is paid in full.
--  * A return invoice cannot be saved on its own (checked when the transaction ends, whatever wrote it). Old return invoices stay as they are.
--  * The Sale Return screen is removed: its permissions and its quick-action button go with it. The restricted code SALE_RETURN stays, an exchange needs it.
--
-- Do not add BEGIN / COMMIT: the migration runner wraps this script in a transaction.

CREATE OR REPLACE FUNCTION sales.post_exchange(p_company uuid, p_store uuid, p_date date, p_client_transaction uuid, p_customer uuid, p_salesman uuid, p_walkin_name text, p_walkin_mobile text, p_device uuid, p_description text, p_return_lines jsonb, p_sale_lines jsonb, p_payments jsonb, p_change core.money)
 RETURNS TABLE(return_invoice_id uuid, sale_invoice_id uuid)
 LANGUAGE plpgsql
AS $function$
DECLARE
    v_walkin   uuid;
    v_customer uuid;
    v_return   uuid;
    v_sale     uuid;
    v_return_net bigint;
    v_sale_credit bigint;
BEGIN
    SELECT id INTO v_walkin FROM contacts.customers WHERE company_id = p_company AND is_walk_in AND NOT is_deleted;
    v_customer := p_customer;
    IF v_customer IS NULL THEN
        IF v_walkin IS NULL THEN
            RAISE EXCEPTION 'the Cash Sale customer of this company is missing: choose a customer for the exchange' USING ERRCODE = 'check_violation';
        END IF;
        v_customer := v_walkin;
    END IF;
    v_return := sales.post_return_invoice(p_company, p_store, p_date, md5(p_client_transaction::text || ':return')::uuid, v_customer,
                                          p_description, p_return_lines, p_device, p_customer IS NULL);
    SELECT -net_amount INTO v_return_net FROM sales.invoices WHERE company_id = p_company AND id = v_return;
    v_sale := sales.post_sale_invoice(p_company, p_store, p_date, p_client_transaction, v_customer, p_salesman, p_walkin_name, p_walkin_mobile, p_device,
                                      p_description, p_sale_lines, p_payments, p_change,
                                      'INVOICE.EXCHANGE_INVOICE.CHANGE_SELLING_PRICE', 'INVOICE.EXCHANGE_INVOICE.GIVE_DISCOUNT',
                                      NULL, NULL, v_return_net);
    UPDATE sales.invoices SET related_invoice_id = v_sale   WHERE company_id = p_company AND id = v_return AND related_invoice_id IS NULL;
    UPDATE sales.invoices SET related_invoice_id = v_return WHERE company_id = p_company AND id = v_sale   AND related_invoice_id IS NULL;
    -- No money is given back and nothing is owed to the customer: the new items cost at least as much as the returned ones and the
    -- customer pays the difference.
    SELECT credit_amount INTO v_sale_credit FROM sales.invoices WHERE company_id = p_company AND id = v_sale;
    IF v_sale_credit <> v_return_net THEN
        RAISE EXCEPTION 'An exchange gives no money back: the new items must cost at least as much as the returned items (%), and the customer pays the difference.', v_return_net
            USING ERRCODE = 'check_violation';
    END IF;
    RETURN QUERY SELECT v_return, v_sale;
END $function$;

CREATE FUNCTION sales.require_exchange_for_return() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sales.invoices WHERE company_id = NEW.company_id AND id = NEW.id AND related_invoice_id IS NOT NULL) THEN
        RAISE EXCEPTION 'Goods can only be returned in an exchange: no money is given back.' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NULL;
END $$;

CREATE CONSTRAINT TRIGGER trg_return_needs_exchange AFTER INSERT ON sales.invoices
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.doc_type = 'RETURN') EXECUTE FUNCTION sales.require_exchange_for_return();

DELETE FROM sec.user_quick_actions WHERE action_code = 'SALE_RETURN';
DELETE FROM sec.user_permissions WHERE permission_code LIKE 'INVOICE.SALE\_RETURN.%';
DELETE FROM sec.role_template_permissions WHERE permission_code LIKE 'INVOICE.SALE\_RETURN.%';
DELETE FROM sec.permissions WHERE code LIKE 'INVOICE.SALE\_RETURN.%';
