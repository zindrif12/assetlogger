-- 0003 · close the gaps the adversarial guarantee tests (db/tests/guarantees.sql) found in 0001.
--  1. Frozen templates: checklist_item_frozen did not cover INSERT, so an item could be added to a published version, and
--     an UPDATE only checked the new version, so a published item could be moved out to a draft. Now both the old and the
--     new parent version are checked, on INSERT, UPDATE and DELETE.
--  2. A published version could be deleted (stopped only by the item foreign key, so not when it had no items) and its
--     tenant_id or any column other than the three listed could change. Now the only permitted change is
--     has_captured_responses false -> true, and a published version cannot be deleted.
--  3. meter_reset accepted negative old/new values; meter readings are non-negative everywhere else.
-- The API only adds, edits and removes items on drafts (ChecklistTemplateVersion.EnsureEditable), so nothing it does changes.

CREATE OR REPLACE FUNCTION trg_checklist_item_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP IN ('UPDATE', 'DELETE')
     AND EXISTS (SELECT 1 FROM checklist_template_version WHERE id = OLD.version_id AND published_at IS NOT NULL) THEN
    RAISE EXCEPTION 'checklist_item % belongs to a published template version and is immutable', OLD.id
      USING ERRCODE = 'check_violation';
  END IF;
  IF TG_OP IN ('INSERT', 'UPDATE')
     AND EXISTS (SELECT 1 FROM checklist_template_version WHERE id = NEW.version_id AND published_at IS NOT NULL) THEN
    RAISE EXCEPTION 'template version % is published: items cannot be added to it', NEW.version_id
      USING ERRCODE = 'check_violation';
  END IF;
  RETURN COALESCE(NEW, OLD);
END $$;
DROP TRIGGER checklist_item_frozen ON checklist_item;
CREATE TRIGGER checklist_item_frozen BEFORE INSERT OR UPDATE OR DELETE ON checklist_item
  FOR EACH ROW EXECUTE FUNCTION trg_checklist_item_frozen();

CREATE OR REPLACE FUNCTION trg_template_version_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.published_at IS NOT NULL THEN
    IF TG_OP = 'DELETE' THEN
      RAISE EXCEPTION 'checklist_template_version % is published and cannot be deleted', OLD.id USING ERRCODE = 'check_violation';
    END IF;
    -- the only permitted change on a published version is flipping has_captured_responses to true
    IF (to_jsonb(NEW) - 'has_captured_responses') IS DISTINCT FROM (to_jsonb(OLD) - 'has_captured_responses')
       OR (OLD.has_captured_responses AND NOT NEW.has_captured_responses) THEN
      RAISE EXCEPTION 'checklist_template_version % is published and immutable', OLD.id USING ERRCODE = 'check_violation';
    END IF;
  END IF;
  RETURN COALESCE(NEW, OLD);
END $$;
DROP TRIGGER template_version_frozen ON checklist_template_version;
CREATE TRIGGER template_version_frozen BEFORE UPDATE OR DELETE ON checklist_template_version
  FOR EACH ROW EXECUTE FUNCTION trg_template_version_frozen();

ALTER TABLE meter_reset ADD CONSTRAINT ck_meter_reset_non_negative CHECK (old_value >= 0 AND new_value >= 0);
