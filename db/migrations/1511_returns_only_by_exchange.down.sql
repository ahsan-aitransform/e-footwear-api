-- Rolls back 1511. An earlier version of the API adds the Sale Return permissions to the catalog again when it starts. Who held them, and who had the
-- quick-action button, is not restored.
DROP TRIGGER trg_return_needs_exchange ON sales.invoices;
DROP FUNCTION sales.require_exchange_for_return();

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
    IF p_customer IS NULL THEN
        SELECT credit_amount INTO v_sale_credit FROM sales.invoices WHERE company_id = p_company AND id = v_sale;
        IF v_sale_credit <> v_return_net THEN
            RAISE EXCEPTION 'With the Cash Sale customer the difference must be paid in full: the new items must cost at least as much as the returned items (%) and the payment must equal the difference. Choose a customer when money is owed back to the customer.', v_return_net
                USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    RETURN QUERY SELECT v_return, v_sale;
END $function$;
