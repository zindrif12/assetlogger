-- AssetLogger · migration 0001 · initial schema (Phase 1, with Phase 2 columns reserved)
-- Applied by the deploy-time migration step as role assetlogger_migrator. The application connects as assetlogger_app.
-- Conventions: uuid v7 keys, timestamptz in UTC, snake_case, enums as smallint (mirrors the C# enums).
-- Transactions and bookkeeping belong to the runner (deploy/docker-compose.yml migrate, scripts/reset-dev-db.ps1): it applies
-- each file with psql --single-transaction and records the version in schema_migration in that same transaction.
-- So no BEGIN/COMMIT and no schema_migration statements in migration files.

CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- ---------- roles ----------
DO $$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'assetlogger_app') THEN
    CREATE ROLE assetlogger_app LOGIN PASSWORD 'change-me-in-env';
  END IF;
END $$;

-- ---------- tenancy ----------
CREATE TABLE tenant (
  id            uuid PRIMARY KEY,
  name          varchar(200) NOT NULL,
  plan_code     varchar(40)  NOT NULL DEFAULT 'pilot',
  is_active     boolean      NOT NULL DEFAULT true,
  created_at    timestamptz  NOT NULL DEFAULT now()
);

CREATE TABLE site (
  id            uuid PRIMARY KEY,
  tenant_id     uuid NOT NULL REFERENCES tenant(id),
  name          varchar(200) NOT NULL,
  address       varchar(400),
  time_zone_id  varchar(64)  NOT NULL DEFAULT 'UTC'
);
CREATE INDEX ix_site_tenant ON site(tenant_id);

CREATE TABLE app_user (
  id            uuid PRIMARY KEY,
  tenant_id     uuid NOT NULL REFERENCES tenant(id),
  full_name     varchar(200) NOT NULL,
  email         varchar(256) NOT NULL,
  phone         varchar(30),
  role          smallint NOT NULL,                     -- 0 Admin 1 OpsManager 2 Supervisor 3 Technician 4 Contractor 5 Auditor
  password_hash varchar(300),
  pin_hash      varchar(300),
  is_active     boolean NOT NULL DEFAULT true,
  UNIQUE (tenant_id, email)
);

-- ---------- assets & tags ----------
CREATE TABLE asset_category (
  id            uuid PRIMARY KEY,
  tenant_id     uuid NOT NULL REFERENCES tenant(id),
  name          varchar(120) NOT NULL,
  meter_type    smallint NOT NULL DEFAULT 0,          -- 0 None 1 Hours 2 Kilometres 3 Cycles 4 kWh
  UNIQUE (tenant_id, name)
);

CREATE TABLE asset (
  id                     uuid PRIMARY KEY,
  tenant_id              uuid NOT NULL REFERENCES tenant(id),
  site_id                uuid NOT NULL REFERENCES site(id),
  category_id            uuid NOT NULL REFERENCES asset_category(id),
  parent_asset_id        uuid REFERENCES asset(id),
  name                   varchar(200) NOT NULL,
  location               varchar(300),
  make                   varchar(120),
  model                  varchar(120),
  serial_number          varchar(120),
  criticality            smallint NOT NULL DEFAULT 1,  -- 0 Low 1 Medium 2 High
  status                 smallint NOT NULL DEFAULT 0,  -- 0 Running 1 Down 2 UnderMaintenance 3 Retired
  install_date           date,
  warranty_expiry        date,
  retired_at             timestamptz,
  retirement_reason      varchar(300),
  final_meter_value      numeric(18,2),
  downtime_cost_per_hour numeric(18,4),
  CHECK (parent_asset_id IS NULL OR parent_asset_id <> id)
);
CREATE INDEX ix_asset_tenant_site   ON asset(tenant_id, site_id);
CREATE INDEX ix_asset_tenant_status ON asset(tenant_id, status);
CREATE UNIQUE INDEX ux_asset_serial ON asset(tenant_id, serial_number) WHERE serial_number IS NOT NULL;

CREATE TABLE label_batch (
  id                 uuid PRIMARY KEY,
  tenant_id          uuid NOT NULL REFERENCES tenant(id),
  quantity           integer NOT NULL CHECK (quantity BETWEEN 1 AND 500),
  created_by_user_id uuid NOT NULL REFERENCES app_user(id),
  created_at         timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE qr_tag (
  id             uuid PRIMARY KEY,
  tenant_id      uuid NOT NULL REFERENCES tenant(id),
  asset_id       uuid REFERENCES asset(id),            -- NULL = unassigned pool tag
  token          varchar(32) NOT NULL,
  short_code     varchar(12) NOT NULL,
  label_batch_id uuid REFERENCES label_batch(id),
  issued_at      timestamptz NOT NULL,
  revoked_at     timestamptz
);
CREATE UNIQUE INDEX ux_qr_tag_token ON qr_tag(token);                                   -- a token resolves to one tag, ever
CREATE UNIQUE INDEX ux_qr_tag_one_active_per_asset ON qr_tag(asset_id) WHERE revoked_at IS NULL AND asset_id IS NOT NULL;
CREATE INDEX ix_qr_tag_short ON qr_tag(tenant_id, short_code);

CREATE TABLE asset_document (
  id                uuid PRIMARY KEY,
  tenant_id         uuid NOT NULL REFERENCES tenant(id),
  asset_id          uuid REFERENCES asset(id),
  category_id       uuid REFERENCES asset_category(id),
  title             varchar(200) NOT NULL,
  blob_key          varchar(600) NOT NULL,
  content_type      varchar(120) NOT NULL,
  size_bytes        bigint NOT NULL,
  offline_nominated boolean NOT NULL DEFAULT false,
  CHECK ((asset_id IS NOT NULL) <> (category_id IS NOT NULL))
);
CREATE INDEX ix_asset_document_asset ON asset_document(asset_id);
CREATE INDEX ix_asset_document_category ON asset_document(category_id);

-- ---------- templates (versioned, frozen once used) ----------
CREATE TABLE checklist_template (
  id          uuid PRIMARY KEY,
  tenant_id   uuid NOT NULL REFERENCES tenant(id),
  category_id uuid REFERENCES asset_category(id),
  name        varchar(160) NOT NULL,
  purpose     smallint NOT NULL DEFAULT 0,             -- 0 Inspection 1 Registration
  is_active   boolean NOT NULL DEFAULT true
);

CREATE TABLE checklist_template_version (
  id                     uuid PRIMARY KEY,
  tenant_id              uuid NOT NULL REFERENCES tenant(id),
  template_id            uuid NOT NULL REFERENCES checklist_template(id),
  version                integer NOT NULL CHECK (version >= 1),
  published_at           timestamptz,
  has_captured_responses boolean NOT NULL DEFAULT false,
  UNIQUE (template_id, version)
);

CREATE TABLE checklist_item (
  id           uuid PRIMARY KEY,
  tenant_id    uuid NOT NULL REFERENCES tenant(id),
  version_id   uuid NOT NULL REFERENCES checklist_template_version(id),
  sequence     integer NOT NULL,
  prompt       varchar(400) NOT NULL,
  type         smallint NOT NULL,                      -- 0 Bool 1 Numeric 2 Choice 3 Text 4 Photo
  is_mandatory boolean NOT NULL DEFAULT false,
  min          numeric(18,4),
  max          numeric(18,4),
  maps_to      varchar(60),
  choices      jsonb NOT NULL DEFAULT '[]'::jsonb,
  UNIQUE (version_id, sequence)
);

-- ---------- scheduling (Phase 2 module; tables created now so Phase 1 data lands in its final shape) ----------
CREATE TABLE maintenance_schedule (
  id                   uuid PRIMARY KEY,
  tenant_id            uuid NOT NULL REFERENCES tenant(id),
  asset_id             uuid NOT NULL REFERENCES asset(id),
  template_id          uuid NOT NULL REFERENCES checklist_template(id),
  name                 varchar(160) NOT NULL,
  trigger              smallint NOT NULL,              -- 0 Time 1 Meter 2 WhicheverFirst
  interval_days        integer,
  meter_type           smallint NOT NULL DEFAULT 0,
  meter_interval       numeric(18,2),
  lead_time_days       integer NOT NULL DEFAULT 7,
  last_completed_at    timestamptz,
  last_completed_meter numeric(18,2),
  next_due_at          timestamptz,
  next_due_meter       numeric(18,2),
  is_active            boolean NOT NULL DEFAULT true
);
CREATE INDEX ix_schedule_asset ON maintenance_schedule(asset_id) WHERE is_active;
CREATE INDEX ix_schedule_due   ON maintenance_schedule(tenant_id, next_due_at) WHERE is_active;

-- ---------- captures (append-only) ----------
CREATE TABLE service_log (
  id                   uuid PRIMARY KEY,
  tenant_id            uuid NOT NULL REFERENCES tenant(id),
  asset_id             uuid NOT NULL REFERENCES asset(id),
  work_order_id        uuid,                            -- Phase 2: FK added in 0002
  technician_user_id   uuid NOT NULL REFERENCES app_user(id),
  template_version_id  uuid NOT NULL REFERENCES checklist_template_version(id),
  submission_id        uuid NOT NULL,
  supersedes_log_id    uuid REFERENCES service_log(id),
  captured_at          timestamptz NOT NULL,           -- device clock
  recorded_at          timestamptz NOT NULL,           -- server clock (authoritative)
  synced_at            timestamptz,
  notes                text,
  correlation_id       varchar(64),
  expected_attachments integer NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX ux_service_log_submission ON service_log(tenant_id, submission_id);   -- idempotent sync
CREATE INDEX ix_service_log_asset ON service_log(asset_id, recorded_at DESC);
CREATE INDEX ix_service_log_tenant_recorded ON service_log(tenant_id, recorded_at DESC);

CREATE TABLE checklist_response (
  id                uuid PRIMARY KEY,
  tenant_id         uuid NOT NULL REFERENCES tenant(id),
  service_log_id    uuid NOT NULL REFERENCES service_log(id),
  checklist_item_id uuid NOT NULL REFERENCES checklist_item(id),
  value_bool        boolean,
  value_numeric     numeric(18,4),
  value_text        varchar(1000),
  out_of_tolerance  boolean NOT NULL DEFAULT false,
  UNIQUE (service_log_id, checklist_item_id)
);

CREATE TABLE meter_reading (
  id                  uuid PRIMARY KEY,
  tenant_id           uuid NOT NULL REFERENCES tenant(id),
  asset_id            uuid NOT NULL REFERENCES asset(id),
  service_log_id      uuid REFERENCES service_log(id),  -- nullable: ad-hoc readings
  meter_type          smallint NOT NULL,
  value               numeric(18,2) NOT NULL CHECK (value >= 0),
  read_at             timestamptz NOT NULL,
  recorded_by_user_id uuid NOT NULL REFERENCES app_user(id),
  warning             boolean NOT NULL DEFAULT false
);
CREATE INDEX ix_meter_reading_latest ON meter_reading(asset_id, meter_type, read_at DESC);

CREATE TABLE meter_reset (
  id                  uuid PRIMARY KEY,
  tenant_id           uuid NOT NULL REFERENCES tenant(id),
  asset_id            uuid NOT NULL REFERENCES asset(id),
  meter_type          smallint NOT NULL,
  old_value           numeric(18,2) NOT NULL,
  new_value           numeric(18,2) NOT NULL,
  reset_at            timestamptz NOT NULL,
  recorded_by_user_id uuid NOT NULL REFERENCES app_user(id)
);
CREATE INDEX ix_meter_reset_asset ON meter_reset(asset_id, meter_type, reset_at DESC);

CREATE TABLE attachment (
  id                uuid PRIMARY KEY,
  tenant_id         uuid NOT NULL REFERENCES tenant(id),
  service_log_id    uuid NOT NULL REFERENCES service_log(id),
  checklist_item_id uuid REFERENCES checklist_item(id),
  blob_key          varchar(600) NOT NULL,
  content_type      varchar(120) NOT NULL,
  size_bytes        bigint NOT NULL CHECK (size_bytes > 0),
  sha256            char(64) NOT NULL,
  captured_at       timestamptz NOT NULL,
  received          boolean NOT NULL DEFAULT false
);
CREATE INDEX ix_attachment_log ON attachment(service_log_id);

CREATE TABLE scan_event (
  id          uuid PRIMARY KEY,
  tenant_id   uuid REFERENCES tenant(id),
  tag_id      uuid,
  asset_id    uuid,
  user_id     uuid,
  outcome     smallint NOT NULL,                       -- 0 Resolved 1 Revoked 2 Unbound 3 NotFound 4 Suspended
  scanned_at  timestamptz NOT NULL DEFAULT now(),
  source_hash varchar(64)                              -- hashed client address for rate analysis, never raw IP
);
CREATE INDEX ix_scan_event_tenant_time ON scan_event(tenant_id, scanned_at DESC);

CREATE TABLE audit_event (
  id            uuid PRIMARY KEY,
  tenant_id     uuid NOT NULL REFERENCES tenant(id),
  entity_type   varchar(60) NOT NULL,
  entity_id     uuid NOT NULL,
  action        varchar(40) NOT NULL,
  actor_user_id uuid,
  occurred_at   timestamptz NOT NULL DEFAULT now(),
  payload       jsonb
);
CREATE INDEX ix_audit_entity ON audit_event(tenant_id, entity_type, entity_id, occurred_at DESC);

-- ---------- template immutability, enforced in the database ----------
CREATE OR REPLACE FUNCTION trg_checklist_item_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE published timestamptz;
BEGIN
  SELECT published_at INTO published FROM checklist_template_version WHERE id = COALESCE(NEW.version_id, OLD.version_id);
  IF published IS NOT NULL THEN
    RAISE EXCEPTION 'checklist_item % belongs to a published template version and is immutable', COALESCE(NEW.id, OLD.id)
      USING ERRCODE = 'check_violation';
  END IF;
  RETURN COALESCE(NEW, OLD);
END $$;
CREATE TRIGGER checklist_item_frozen BEFORE UPDATE OR DELETE ON checklist_item FOR EACH ROW EXECUTE FUNCTION trg_checklist_item_frozen();

CREATE OR REPLACE FUNCTION trg_template_version_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.published_at IS NOT NULL THEN
    -- the only permitted change on a published version is flipping has_captured_responses to true
    IF NEW.published_at IS DISTINCT FROM OLD.published_at OR NEW.template_id <> OLD.template_id OR NEW.version <> OLD.version
       OR (OLD.has_captured_responses AND NOT NEW.has_captured_responses) THEN
      RAISE EXCEPTION 'checklist_template_version % is published and immutable', OLD.id USING ERRCODE = 'check_violation';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER template_version_frozen BEFORE UPDATE ON checklist_template_version FOR EACH ROW EXECUTE FUNCTION trg_template_version_frozen();

-- ---------- append-only by permission, not by convention ----------
GRANT USAGE ON SCHEMA public TO assetlogger_app;
GRANT SELECT, INSERT, UPDATE ON tenant, site, app_user, asset_category, asset, label_batch, qr_tag, asset_document,
      checklist_template, checklist_template_version, checklist_item, maintenance_schedule TO assetlogger_app;
GRANT SELECT, INSERT ON service_log, checklist_response, meter_reading, meter_reset, scan_event, audit_event TO assetlogger_app;
GRANT SELECT, INSERT, UPDATE (received) ON attachment TO assetlogger_app;   -- the one mutable bit: upload confirmation
-- No DELETE anywhere for the app role. No UPDATE on evidence tables.
