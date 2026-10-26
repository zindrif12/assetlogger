-- AssetLogger · adversarial tests of the database guarantees (test guide L-04…L-06, plan "Database guarantees: automate in CI").
-- Attacks the schema directly, underneath the API: as the application role (assetlogger_app) and, where a trigger is the
-- guard, as the superuser too. Every attack must be refused with the expected SQLSTATE; every control must be accepted.
--
--   psql -h localhost -U postgres -d assetlogger_qa -v ON_ERROR_STOP=1 -f db/tests/guarantees.sql
--
-- Needs a superuser (it switches to assetlogger_app with SET ROLE) and a database with migrations + db/seed_dev.sql applied.
-- Changes nothing: it runs in one transaction that is rolled back, and each attack runs in its own subtransaction.
-- Prints PASS/FAIL per check; any FAIL raises an error, so psql exits non-zero (3) with ON_ERROR_STOP=1.
\set ON_ERROR_STOP 1
\set QUIET 1
\pset footer off
\pset tuples_only on
BEGIN;

DO $$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM tenant WHERE id = '019930a0-0000-7000-8000-000000000001') THEN
    RAISE EXCEPTION 'db/seed_dev.sql is not loaded in this database: the guarantee tests use its fixed ids';
  END IF;
  IF NOT (SELECT rolsuper FROM pg_roles WHERE rolname = current_user) THEN
    RAISE EXCEPTION 'run as a superuser (postgres): the tests attack as both the superuser and assetlogger_app';
  END IF;
END $$;

CREATE TEMP TABLE guarantee_result (n serial, id text, label text, ok boolean, detail text) ON COMMIT DROP;

-- Runs p_stmt (as p_role when given) in a subtransaction that is always rolled back, and records whether it ended with
-- the expected SQLSTATE. p_expect NULL = a control that must be accepted. p_match = text the error message must contain
-- (e.g. the constraint name), so a refusal for the wrong reason does not count as a pass.
CREATE FUNCTION pg_temp.attack(p_id text, p_label text, p_stmt text, p_role text, p_expect text, p_match text DEFAULT NULL)
RETURNS SETOF void LANGUAGE plpgsql AS $f$
DECLARE v_state text; v_msg text;
BEGIN
  BEGIN
    IF p_role IS NOT NULL THEN EXECUTE format('SET LOCAL ROLE %I', p_role); END IF;
    EXECUTE p_stmt;
    RAISE EXCEPTION 'accepted' USING ERRCODE = 'AL000';      -- undo whatever the statement did, role included
  EXCEPTION WHEN OTHERS THEN
    GET STACKED DIAGNOSTICS v_state = RETURNED_SQLSTATE, v_msg = MESSAGE_TEXT;
  END;
  INSERT INTO guarantee_result (id, label, ok, detail) VALUES (p_id, p_label,
    v_state = COALESCE(p_expect, 'AL000') AND (p_match IS NULL OR v_msg LIKE '%' || p_match || '%'),
    CASE WHEN v_state = 'AL000' THEN 'accepted' ELSE v_state || ': ' || v_msg END);
END $f$;

CREATE FUNCTION pg_temp.assert(p_id text, p_label text, p_ok boolean, p_detail text) RETURNS SETOF void LANGUAGE plpgsql AS $f$
BEGIN
  INSERT INTO guarantee_result (id, label, ok, detail) VALUES (p_id, p_label, COALESCE(p_ok, false), p_detail);
END $f$;

-- ---------- fixtures (rolled back at the end): one service log with every kind of evidence row, and a draft version ----------
INSERT INTO service_log (id, tenant_id, asset_id, technician_user_id, template_version_id, submission_id, captured_at, recorded_at, notes)
VALUES ('0193f000-0000-7000-8000-00000000a001', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041',
        '019930a0-0000-7000-8000-000000000022', '019930a0-0000-7000-8000-000000000071', '0193f000-0000-7000-8000-00000000b001', now(), now(), 'original');
INSERT INTO checklist_response (id, tenant_id, service_log_id, checklist_item_id, value_bool)
VALUES ('0193f000-0000-7000-8000-00000000a002', '019930a0-0000-7000-8000-000000000001', '0193f000-0000-7000-8000-00000000a001', '019930a0-0000-7000-8000-000000000081', true);
INSERT INTO meter_reading (id, tenant_id, asset_id, service_log_id, meter_type, value, read_at, recorded_by_user_id)
VALUES ('0193f000-0000-7000-8000-00000000a003', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', '0193f000-0000-7000-8000-00000000a001', 1, 13000, now(), '019930a0-0000-7000-8000-000000000022');
INSERT INTO meter_reset (id, tenant_id, asset_id, meter_type, old_value, new_value, reset_at, recorded_by_user_id)
VALUES ('0193f000-0000-7000-8000-00000000a004', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', 1, 13000, 0, now(), '019930a0-0000-7000-8000-000000000022');
INSERT INTO attachment (id, tenant_id, service_log_id, checklist_item_id, blob_key, content_type, size_bytes, sha256, captured_at)
VALUES ('0193f000-0000-7000-8000-00000000a005', '019930a0-0000-7000-8000-000000000001', '0193f000-0000-7000-8000-00000000a001', '019930a0-0000-7000-8000-000000000083', 't/x/belt.jpg', 'image/jpeg', 1234, repeat('a', 64), now());
INSERT INTO scan_event (id, tenant_id, outcome) VALUES ('0193f000-0000-7000-8000-00000000a006', '019930a0-0000-7000-8000-000000000001', 0);
INSERT INTO audit_event (id, tenant_id, entity_type, entity_id, action) VALUES ('0193f000-0000-7000-8000-00000000a007', '019930a0-0000-7000-8000-000000000001', 'service_log', '0193f000-0000-7000-8000-00000000a001', 'created');
INSERT INTO checklist_template_version (id, tenant_id, template_id, version) VALUES ('0193f000-0000-7000-8000-00000000c002', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000061', 2);
INSERT INTO checklist_item (id, tenant_id, version_id, sequence, prompt, type) VALUES ('0193f000-0000-7000-8000-00000000c012', '019930a0-0000-7000-8000-000000000001', '0193f000-0000-7000-8000-00000000c002', 1, 'Draft question', 0);

-- ---------- L-04 · append-only: the application role can add evidence but never rewrite or remove it ----------
SELECT pg_temp.assert('L-04', 'assetlogger_app is not a superuser and cannot bypass RLS',
  NOT rolsuper AND NOT rolbypassrls, format('rolsuper=%s rolbypassrls=%s', rolsuper, rolbypassrls)) FROM pg_roles WHERE rolname = 'assetlogger_app';
SELECT pg_temp.assert('L-04', 'assetlogger_app owns no table (an owner ignores its own grants)',
  count(*) = 0, coalesce(string_agg(tablename, ', '), 'none')) FROM pg_tables WHERE schemaname = 'public' AND tableowner = 'assetlogger_app';
SELECT pg_temp.attack('L-04', format('app role cannot UPDATE %s', t), format('UPDATE %I SET id = id', t), 'assetlogger_app', '42501', 'permission denied')
  FROM unnest(ARRAY['service_log', 'checklist_response', 'meter_reading', 'meter_reset', 'scan_event', 'audit_event']) AS t;
SELECT pg_temp.attack('L-04', 'app role cannot rewrite service_log.notes (guide L-04)', $$UPDATE service_log SET notes = 'rewritten'$$, 'assetlogger_app', '42501', 'permission denied');
SELECT pg_temp.attack('L-04', 'app role cannot rewrite attachment.sha256', $$UPDATE attachment SET sha256 = repeat('0', 64)$$, 'assetlogger_app', '42501', 'permission denied');
SELECT pg_temp.attack('L-04', 'app role cannot repoint attachment.blob_key', $$UPDATE attachment SET blob_key = 'elsewhere.jpg'$$, 'assetlogger_app', '42501', 'permission denied');
SELECT pg_temp.attack('L-04', format('app role cannot DELETE from %s', tablename), format('DELETE FROM %I', tablename), 'assetlogger_app', '42501', 'permission denied')
  FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename;
SELECT pg_temp.attack('L-04', 'app role cannot TRUNCATE service_log', 'TRUNCATE service_log CASCADE', 'assetlogger_app', '42501', 'permission denied');
SELECT pg_temp.attack('L-04', 'app role cannot disable the template freeze trigger', 'ALTER TABLE checklist_item DISABLE TRIGGER checklist_item_frozen', 'assetlogger_app', '42501', 'must be owner');
SELECT pg_temp.attack('L-04', 'app role cannot switch triggers off (session_replication_role)', 'SET session_replication_role = replica', 'assetlogger_app', '42501');
-- controls: the same role can still do its job
SELECT pg_temp.attack('L-04', 'control: app role can read service_log', 'SELECT count(*) FROM service_log', 'assetlogger_app', NULL);
SELECT pg_temp.attack('L-04', 'control: app role can INSERT a service_log',
  $$INSERT INTO service_log (id, tenant_id, asset_id, technician_user_id, template_version_id, submission_id, captured_at, recorded_at)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', '019930a0-0000-7000-8000-000000000022',
            '019930a0-0000-7000-8000-000000000071', gen_random_uuid(), now(), now())$$, 'assetlogger_app', NULL);
SELECT pg_temp.attack('L-04', 'control: app role can confirm an upload (attachment.received)', 'UPDATE attachment SET received = true', 'assetlogger_app', NULL);

-- ---------- L-05 · frozen templates: a published version never changes, not even for the superuser ----------
SELECT pg_temp.attack('L-05', format('%s cannot edit a published item (guide L-05)', coalesce(r, 'superuser')),
  $$UPDATE checklist_item SET prompt = 'Tampered' WHERE id = '019930a0-0000-7000-8000-000000000081'$$, r, '23514', 'immutable')
  FROM (VALUES (NULL), ('assetlogger_app')) AS v(r);
SELECT pg_temp.attack('L-05', 'superuser cannot delete a published item',
  $$DELETE FROM checklist_item WHERE id = '019930a0-0000-7000-8000-000000000081'$$, NULL, '23514', 'immutable');
SELECT pg_temp.attack('L-05', format('%s cannot add an item to a published version', coalesce(r, 'superuser')),
  $$INSERT INTO checklist_item (id, tenant_id, version_id, sequence, prompt, type)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000071', 9, 'Sneaked in', 0)$$, r, '23514', 'published')
  FROM (VALUES (NULL), ('assetlogger_app')) AS v(r);
SELECT pg_temp.attack('L-05', 'superuser cannot move a published item out to a draft version',
  $$UPDATE checklist_item SET version_id = '0193f000-0000-7000-8000-00000000c002', sequence = 7 WHERE id = '019930a0-0000-7000-8000-000000000081'$$, NULL, '23514', 'immutable');
SELECT pg_temp.attack('L-05', 'superuser cannot move a draft item into a published version',
  $$UPDATE checklist_item SET version_id = '019930a0-0000-7000-8000-000000000071', sequence = 9 WHERE id = '0193f000-0000-7000-8000-00000000c012'$$, NULL, '23514', 'published');
SELECT pg_temp.attack('L-05', format('%s cannot un-publish a version', coalesce(r, 'superuser')),
  $$UPDATE checklist_template_version SET published_at = NULL WHERE id = '019930a0-0000-7000-8000-000000000071'$$, r, '23514', 'immutable')
  FROM (VALUES (NULL), ('assetlogger_app')) AS v(r);
SELECT pg_temp.attack('L-05', 'superuser cannot back-date a publication',
  $$UPDATE checklist_template_version SET published_at = published_at - interval '1 year' WHERE id = '019930a0-0000-7000-8000-000000000071'$$, NULL, '23514', 'immutable');
SELECT pg_temp.attack('L-05', 'superuser cannot renumber a published version',
  $$UPDATE checklist_template_version SET version = 5 WHERE id = '019930a0-0000-7000-8000-000000000071'$$, NULL, '23514', 'immutable');
SELECT pg_temp.attack('L-05', 'superuser cannot move a published version to another tenant',
  $$UPDATE checklist_template_version SET tenant_id = gen_random_uuid() WHERE id = '019930a0-0000-7000-8000-000000000071'$$, NULL, '23514', 'immutable');
SELECT pg_temp.attack('L-05', 'superuser cannot delete a published version',
  $$DELETE FROM checklist_template_version WHERE id = '019930a0-0000-7000-8000-000000000071'$$, NULL, '23514', 'cannot be deleted');
SELECT pg_temp.attack('L-05', 'a captured version cannot be marked uncaptured',
  $$UPDATE checklist_template_version SET has_captured_responses = true WHERE id = '019930a0-0000-7000-8000-000000000071';
    UPDATE checklist_template_version SET has_captured_responses = false WHERE id = '019930a0-0000-7000-8000-000000000071'$$, NULL, '23514', 'immutable');
-- controls: drafts stay editable, publishing and the first capture are allowed
SELECT pg_temp.attack('L-05', 'control: app role can mark a published version captured',
  $$UPDATE checklist_template_version SET has_captured_responses = true WHERE id = '019930a0-0000-7000-8000-000000000071'$$, 'assetlogger_app', NULL);
SELECT pg_temp.attack('L-05', 'control: app role can add, edit and remove draft items',
  $$INSERT INTO checklist_item (id, tenant_id, version_id, sequence, prompt, type)
      VALUES ('0193f000-0000-7000-8000-00000000c013', '019930a0-0000-7000-8000-000000000001', '0193f000-0000-7000-8000-00000000c002', 2, 'Another', 0);
    UPDATE checklist_item SET prompt = 'Edited' WHERE id = '0193f000-0000-7000-8000-00000000c012';$$, 'assetlogger_app', NULL);
SELECT pg_temp.attack('L-05', 'control: superuser can delete a draft item',
  $$DELETE FROM checklist_item WHERE id = '0193f000-0000-7000-8000-00000000c012'$$, NULL, NULL);
SELECT pg_temp.attack('L-05', 'control: app role can publish a draft',
  $$UPDATE checklist_template_version SET published_at = now() WHERE id = '0193f000-0000-7000-8000-00000000c002'$$, 'assetlogger_app', NULL);

-- ---------- L-06 · one active tag per asset; a token is never reused ----------
SELECT pg_temp.attack('L-06', format('%s cannot give Generator 2 a second active tag (guide L-06)', coalesce(r, 'superuser')),
  $$INSERT INTO qr_tag (id, tenant_id, asset_id, token, short_code, issued_at)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', 'SecondTagForGen02xxxxxx', 'X', now())$$,
  r, '23505', 'ux_qr_tag_one_active_per_asset') FROM (VALUES (NULL), ('assetlogger_app')) AS v(r);
SELECT pg_temp.attack('L-06', 'app role cannot bind a pool tag to an asset that already has an active tag',
  $$UPDATE qr_tag SET asset_id = '019930a0-0000-7000-8000-000000000041' WHERE id = '019930a0-0000-7000-8000-000000000054'$$, 'assetlogger_app', '23505', 'ux_qr_tag_one_active_per_asset');
SELECT pg_temp.attack('L-06', 'app role cannot re-activate a revoked tag while another is active',
  $$INSERT INTO qr_tag (id, tenant_id, asset_id, token, short_code, issued_at, revoked_at)
      VALUES ('0193f000-0000-7000-8000-00000000d001', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', 'OldRevokedGen02Tagxxxxx', 'OLD', now(), now());
    UPDATE qr_tag SET revoked_at = NULL WHERE id = '0193f000-0000-7000-8000-00000000d001'$$, 'assetlogger_app', '23505', 'ux_qr_tag_one_active_per_asset');
SELECT pg_temp.attack('L-06', 'a token is never reused, even revoked or in another tenant',
  $$INSERT INTO tenant (id, name) VALUES ('0193f000-0000-7000-8000-00000000e001', 'Other tenant');
    INSERT INTO qr_tag (id, tenant_id, asset_id, token, short_code, issued_at, revoked_at)
      VALUES (gen_random_uuid(), '0193f000-0000-7000-8000-00000000e001', NULL, 'GEN02demoTokenAbc123XYZq', 'DUP', now(), now())$$, NULL, '23505', 'ux_qr_tag_token');
SELECT pg_temp.attack('L-06', 'control: app role can revoke and reissue (new active tag after the old is revoked)',
  $$UPDATE qr_tag SET revoked_at = now() WHERE id = '019930a0-0000-7000-8000-000000000051';
    INSERT INTO qr_tag (id, tenant_id, asset_id, token, short_code, issued_at)
      VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', 'ReissuedGen02Tokenxxxxx', 'GEN2-R1', now())$$, 'assetlogger_app', NULL);

-- ---------- unique submissions: a replayed sync can never create a second log ----------
SELECT pg_temp.attack('SUB', 'app role cannot insert a second log with the same submission_id',
  $$INSERT INTO service_log (id, tenant_id, asset_id, technician_user_id, template_version_id, submission_id, captured_at, recorded_at)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', '019930a0-0000-7000-8000-000000000022',
            '019930a0-0000-7000-8000-000000000071', '0193f000-0000-7000-8000-00000000b001', now(), now())$$, 'assetlogger_app', '23505', 'ux_service_log_submission');
SELECT pg_temp.attack('SUB', 'app role cannot answer the same item twice in one log',
  $$INSERT INTO checklist_response (id, tenant_id, service_log_id, checklist_item_id, value_bool)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '0193f000-0000-7000-8000-00000000a001', '019930a0-0000-7000-8000-000000000081', false)$$,
  'assetlogger_app', '23505', NULL);

-- ---------- non-negative meters ----------
SELECT pg_temp.attack('MTR', format('app role cannot record a meter reading of %s', v), format(
  $$INSERT INTO meter_reading (id, tenant_id, asset_id, meter_type, value, read_at, recorded_by_user_id)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', 1, %s, now(), '019930a0-0000-7000-8000-000000000022')$$, v),
  'assetlogger_app', '23514', 'meter_reading_value_check') FROM unnest(ARRAY['-1', '-0.01']) AS v;
SELECT pg_temp.attack('MTR', format('app role cannot record a meter reset with a negative %s value', w), format(
  $$INSERT INTO meter_reset (id, tenant_id, asset_id, meter_type, old_value, new_value, reset_at, recorded_by_user_id)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', 1, %s, %s, now(), '019930a0-0000-7000-8000-000000000022')$$,
  CASE w WHEN 'old' THEN '-5' ELSE '100' END, CASE w WHEN 'new' THEN '-5' ELSE '0' END),
  'assetlogger_app', '23514', 'ck_meter_reset_non_negative') FROM unnest(ARRAY['old', 'new']) AS w;
SELECT pg_temp.attack('MTR', 'app role cannot store an empty attachment (size_bytes 0)',
  $$INSERT INTO attachment (id, tenant_id, service_log_id, blob_key, content_type, size_bytes, sha256, captured_at)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '0193f000-0000-7000-8000-00000000a001', 'k', 'image/jpeg', 0, repeat('b', 64), now())$$,
  'assetlogger_app', '23514', 'attachment_size_bytes_check');
SELECT pg_temp.attack('MTR', 'control: app role can record a meter reading of 0 (a new meter)',
  $$INSERT INTO meter_reading (id, tenant_id, asset_id, meter_type, value, read_at, recorded_by_user_id)
    VALUES (gen_random_uuid(), '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000044', 1, 0, now(), '019930a0-0000-7000-8000-000000000022')$$, 'assetlogger_app', NULL);

-- ---------- report ----------
\pset tuples_only off
SELECT CASE WHEN ok THEN 'PASS' ELSE 'FAIL' END AS result, id, label, CASE WHEN ok THEN '' ELSE detail END AS detail
  FROM guarantee_result ORDER BY n;
SELECT format('%s checks: %s passed, %s failed', count(*), count(*) FILTER (WHERE ok), count(*) FILTER (WHERE NOT ok)) AS summary FROM guarantee_result;
DO $$ DECLARE f int; BEGIN
  SELECT count(*) INTO f FROM guarantee_result WHERE NOT ok;
  IF f > 0 THEN RAISE EXCEPTION '% database guarantee check(s) failed', f; END IF;
END $$;
ROLLBACK;
