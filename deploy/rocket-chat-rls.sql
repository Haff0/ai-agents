-- Apply AFTER AddHaffChat and its additive watermark/budget migrations, with the schema owner.
-- Idempotent; mirrors RowLevelSecuritySql. App role must not be superuser/BYPASSRLS.
BEGIN;
ALTER TABLE "ChatBindings" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "ChatBindings" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS hrm_tenant_isolation ON "ChatBindings";
CREATE POLICY hrm_tenant_isolation ON "ChatBindings" USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid) WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
ALTER TABLE "ChatGrants" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "ChatGrants" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS hrm_tenant_isolation ON "ChatGrants";
CREATE POLICY hrm_tenant_isolation ON "ChatGrants" USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid) WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
ALTER TABLE "ChatConversations" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "ChatConversations" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS hrm_tenant_isolation ON "ChatConversations";
CREATE POLICY hrm_tenant_isolation ON "ChatConversations" USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid) WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
ALTER TABLE "ChatTurns" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "ChatTurns" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS hrm_tenant_isolation ON "ChatTurns";
CREATE POLICY hrm_tenant_isolation ON "ChatTurns" USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid) WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
ALTER TABLE "ChatReplies" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "ChatReplies" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS hrm_tenant_isolation ON "ChatReplies";
CREATE POLICY hrm_tenant_isolation ON "ChatReplies" USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid) WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
ALTER TABLE "ChatTenantLeases" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "ChatTenantLeases" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS hrm_tenant_isolation ON "ChatTenantLeases";
CREATE POLICY hrm_tenant_isolation ON "ChatTenantLeases" USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid) WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
COMMIT;
