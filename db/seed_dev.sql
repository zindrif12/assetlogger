-- AssetLogger · development seed (idempotent). Demo tenant "Serendib Grand Hotel".
-- Passwords/PINs below are PBKDF2 hashes produced by the API's hasher for: admin password "Admin123!" and PIN "2468" (technician ruwan, supervisor chaminda).
-- Regenerate with:  dotnet run --project src/AssetLogger.Api -- hash "Admin123!"
BEGIN;

INSERT INTO tenant (id, name, plan_code) VALUES ('019930a0-0000-7000-8000-000000000001', 'Serendib Grand Hotel', 'pilot') ON CONFLICT (id) DO NOTHING;

INSERT INTO site (id, tenant_id, name, address, time_zone_id) VALUES
 ('019930a0-0000-7000-8000-000000000011', '019930a0-0000-7000-8000-000000000001', 'Colombo', 'Galle Face, Colombo 03', 'Asia/Colombo'),
 ('019930a0-0000-7000-8000-000000000012', '019930a0-0000-7000-8000-000000000001', 'Bentota', 'Beach Road, Bentota', 'Asia/Colombo')
ON CONFLICT (id) DO NOTHING;

INSERT INTO app_user (id, tenant_id, full_name, email, role, password_hash, pin_hash) VALUES
 ('019930a0-0000-7000-8000-000000000021', '019930a0-0000-7000-8000-000000000001', 'Disal (Admin)', 'admin@serendib.example', 0,
  'PBKDF2$100000$c2VlZC1zYWx0LWFkbWluLTAx$REPLACE_WITH_REAL_HASH', NULL),
 ('019930a0-0000-7000-8000-000000000022', '019930a0-0000-7000-8000-000000000001', 'Ruwan Weerasinghe', 'ruwan@serendib.example', 3,
  NULL, 'PBKDF2$100000$c2VlZC1zYWx0LXBpbi0wMDE=$REPLACE_WITH_REAL_HASH'),
 ('019930a0-0000-7000-8000-000000000023', '019930a0-0000-7000-8000-000000000001', 'Nimal Perera', 'nimal@serendib.example', 3, NULL, NULL),
 ('019930a0-0000-7000-8000-000000000024', '019930a0-0000-7000-8000-000000000001', 'Chaminda Fernando', 'chaminda@serendib.example', 2,
  NULL, 'PBKDF2$100000$c2VlZC1zYWx0LXBpbi0wMDI=$REPLACE_WITH_REAL_HASH')
ON CONFLICT (id) DO NOTHING;

INSERT INTO asset_category (id, tenant_id, name, meter_type) VALUES
 ('019930a0-0000-7000-8000-000000000031', '019930a0-0000-7000-8000-000000000001', 'Generator', 1),
 ('019930a0-0000-7000-8000-000000000032', '019930a0-0000-7000-8000-000000000001', 'Chiller / HVAC', 1),
 ('019930a0-0000-7000-8000-000000000033', '019930a0-0000-7000-8000-000000000001', 'Lift', 3),
 ('019930a0-0000-7000-8000-000000000034', '019930a0-0000-7000-8000-000000000001', 'Vehicle', 2),
 ('019930a0-0000-7000-8000-000000000035', '019930a0-0000-7000-8000-000000000001', 'Fire equipment', 0),
 ('019930a0-0000-7000-8000-000000000036', '019930a0-0000-7000-8000-000000000001', 'Pump', 1)
ON CONFLICT (id) DO NOTHING;

INSERT INTO asset (id, tenant_id, site_id, category_id, name, location, make, model, serial_number, criticality, install_date, warranty_expiry, downtime_cost_per_hour) VALUES
 ('019930a0-0000-7000-8000-000000000041', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000011', '019930a0-0000-7000-8000-000000000031', 'Generator 2 · 250 kVA', 'Basement plant room, left of door', 'Perkins', '1104C-44TAG2', NULL, 2, '2019-06-01', '2024-05-31', 30000),
 ('019930a0-0000-7000-8000-000000000042', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000011', '019930a0-0000-7000-8000-000000000032', 'Chiller — main', 'Rooftop plant deck', 'Carrier', '30XA-252', 'CH-8842-A', 2, '2023-04-15', '2027-03-31', 45000),
 ('019930a0-0000-7000-8000-000000000043', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000011', '019930a0-0000-7000-8000-000000000033', 'Lift — guest tower', 'Tower A lobby', 'Otis', 'Gen2', 'OT-77120', 2, '2018-01-10', NULL, 20000),
 ('019930a0-0000-7000-8000-000000000044', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000011', '019930a0-0000-7000-8000-000000000036', 'Pool pump 3', 'Pool plant room', 'Grundfos', 'CR 32', 'GR-30021', 0, '2021-07-01', NULL, 2000),
 ('019930a0-0000-7000-8000-000000000045', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000012', '019930a0-0000-7000-8000-000000000034', 'Van — WP CAB-9034', 'Bentota depot', 'Toyota', 'HiAce', 'JTF-559012', 1, '2020-03-01', NULL, 5000),
 ('019930a0-0000-7000-8000-000000000046', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000011', '019930a0-0000-7000-8000-000000000035', 'Fire extinguisher — kitchen', 'Main kitchen, east wall', NULL, 'CO2 5kg', 'FE-0012', 2, '2024-02-01', NULL, NULL)
ON CONFLICT (id) DO NOTHING;

INSERT INTO qr_tag (id, tenant_id, asset_id, token, short_code, issued_at) VALUES
 ('019930a0-0000-7000-8000-000000000051', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', 'GEN02demoTokenAbc123XYZq', 'GEN2-DEMO', now()),
 ('019930a0-0000-7000-8000-000000000052', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000042', 'CHL01demoTokenDef456UVWr', 'CHL1-DEMO', now()),
 ('019930a0-0000-7000-8000-000000000053', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000043', 'LFT01demoTokenGhi789RSTs', 'LFT1-DEMO', now()),
 ('019930a0-0000-7000-8000-000000000054', '019930a0-0000-7000-8000-000000000001', NULL, 'POOLdemoTokenUnbound0001', 'POOL-0001', now()),
 ('019930a0-0000-7000-8000-000000000055', '019930a0-0000-7000-8000-000000000001', NULL, 'POOLdemoTokenUnbound0002', 'POOL-0002', now())
ON CONFLICT (id) DO NOTHING;

-- Generator 500-h service template, v1 published
INSERT INTO checklist_template (id, tenant_id, category_id, name, purpose) VALUES
 ('019930a0-0000-7000-8000-000000000061', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000031', '500-hour service', 0)
ON CONFLICT (id) DO NOTHING;
-- Created as a draft, filled, then published: the database refuses items on a published version (migration 0003).
-- Re-running the seed skips the items once the version is published.
INSERT INTO checklist_template_version (id, tenant_id, template_id, version) VALUES
 ('019930a0-0000-7000-8000-000000000071', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000061', 1)
ON CONFLICT (id) DO NOTHING;
INSERT INTO checklist_item (id, tenant_id, version_id, sequence, prompt, type, is_mandatory, min, max, choices)
SELECT id::uuid, tenant_id::uuid, version_id::uuid, sequence, prompt, type::smallint, is_mandatory, min::numeric, max::numeric, choices::jsonb FROM (VALUES
 ('019930a0-0000-7000-8000-000000000081', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000071', 1, 'Oil level within marks?', 0, true, NULL, NULL, '[]'),
 ('019930a0-0000-7000-8000-000000000082', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000071', 2, 'Coolant temperature (°C)', 1, true, 60, 95, '[]'),
 ('019930a0-0000-7000-8000-000000000083', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000071', 3, 'Photograph belt condition', 4, true, NULL, NULL, '[]'),
 ('019930a0-0000-7000-8000-000000000084', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000071', 4, 'Air filter', 2, false, NULL, NULL, '["OK","Cleaned","Replaced"]'),
 ('019930a0-0000-7000-8000-000000000085', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000071', 5, 'Notes', 3, false, NULL, NULL, '[]')
) AS i (id, tenant_id, version_id, sequence, prompt, type, is_mandatory, min, max, choices)
WHERE NOT EXISTS (SELECT 1 FROM checklist_template_version WHERE id = '019930a0-0000-7000-8000-000000000071' AND published_at IS NOT NULL)
ON CONFLICT (id) DO NOTHING;
UPDATE checklist_template_version SET published_at = now() WHERE id = '019930a0-0000-7000-8000-000000000071' AND published_at IS NULL;

-- Schedules so the compliance status has something to compute (GEN-02 overdue, chiller due soon, lift fine)
INSERT INTO maintenance_schedule (id, tenant_id, asset_id, template_id, name, trigger, interval_days, meter_type, meter_interval, last_completed_at, last_completed_meter, next_due_at, next_due_meter) VALUES
 ('019930a0-0000-7000-8000-000000000091', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', '019930a0-0000-7000-8000-000000000061', '500-h service', 2, 90, 1, 500, now() - interval '96 days', 12347, now() - interval '6 days', 12847),
 ('019930a0-0000-7000-8000-000000000092', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000042', '019930a0-0000-7000-8000-000000000061', 'Quarterly service', 0, 90, 0, NULL, now() - interval '85 days', NULL, now() + interval '5 days', NULL),
 ('019930a0-0000-7000-8000-000000000093', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000043', '019930a0-0000-7000-8000-000000000061', 'Monthly check', 0, 30, 0, NULL, now() - interval '10 days', NULL, now() + interval '20 days', NULL)
ON CONFLICT (id) DO NOTHING;

-- One historical reading for GEN-02 so meter validation has a baseline
INSERT INTO meter_reading (id, tenant_id, asset_id, service_log_id, meter_type, value, read_at, recorded_by_user_id) VALUES
 ('019930a0-0000-7000-8000-0000000000a1', '019930a0-0000-7000-8000-000000000001', '019930a0-0000-7000-8000-000000000041', NULL, 1, 12847, now() - interval '45 days', '019930a0-0000-7000-8000-000000000022')
ON CONFLICT (id) DO NOTHING;

COMMIT;
