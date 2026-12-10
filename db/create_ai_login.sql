-- Ask AI (migration 1532): the login the API uses to run the SQL that the language model writes. Run once per server, as the owner (postgres),
-- AFTER migration 1532, and put the same password in the API's ConnectionStrings:AskAiReader.
--
--   psql -h localhost -U postgres -d E-Footwear -v pw="'choose-a-long-random-password'" -f create_ai_login.sql
--
-- The login can only read the views of schema ask_ai (through pos_ai_reader). It is NOT a member of pos_app and never a superuser:
-- the API refuses to use it otherwise. Row-level security limits it to the company and stores of the person asking, which the API sets for
-- every question. Every transaction is read-only and stops after 5 seconds, even if the API forgot to say so.

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pos_ai_login') THEN
        CREATE ROLE pos_ai_login LOGIN NOBYPASSRLS NOSUPERUSER NOCREATEDB NOCREATEROLE CONNECTION LIMIT 5;
    END IF;
END $$;

GRANT pos_ai_reader TO pos_ai_login;
ALTER ROLE pos_ai_login PASSWORD :pw;
ALTER ROLE pos_ai_login SET default_transaction_read_only = on;
ALTER ROLE pos_ai_login SET statement_timeout = '5s';
ALTER ROLE pos_ai_login SET search_path = ask_ai;

-- the login role may only connect to this database
SELECT format('GRANT CONNECT ON DATABASE %I TO pos_ai_login', current_database()) \gexec
