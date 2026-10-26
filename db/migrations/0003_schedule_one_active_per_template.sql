-- One active schedule per asset and checklist template: a capture on a template advances every active schedule that uses it.
-- Fails if a tenant already has two active schedules on one asset and template; deactivate the extra one first.
CREATE UNIQUE INDEX ux_schedule_asset_template_active ON maintenance_schedule (tenant_id, asset_id, template_id) WHERE is_active;
