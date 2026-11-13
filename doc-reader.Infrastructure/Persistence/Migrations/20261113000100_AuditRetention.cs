using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace doc_reader.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ChatDbContext))]
[Migration("20261113000100_AuditRetention")]
public sealed class AuditRetention : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE public.audit_retention_policy (
            singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
            min_retention_days integer NOT NULL CHECK (min_retention_days > 0),
            max_batch_size integer NOT NULL CHECK (max_batch_size > 0)
        );
        REVOKE ALL ON public.audit_retention_policy FROM PUBLIC;
        CREATE FUNCTION public.audit_retention_purge(retain_days integer, batch_size integer, request_id text)
        RETURNS integer LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public AS $$
        DECLARE removed integer; cutoff timestamptz; policy_days integer; policy_batch integer;
        BEGIN
            IF retain_days IS NULL OR retain_days <= 0 OR batch_size IS NULL OR batch_size <= 0
                OR request_id IS NULL OR request_id !~ '^[a-zA-Z0-9_.-]{1,64}$' THEN
                RAISE EXCEPTION 'Invalid retention parameters' USING ERRCODE = '22023';
            END IF;
            SELECT min_retention_days, max_batch_size INTO policy_days, policy_batch
                FROM public.audit_retention_policy WHERE singleton = true FOR SHARE;
            IF policy_days IS NULL OR retain_days < policy_days OR batch_size > policy_batch THEN
                RAISE EXCEPTION 'Retention parameters violate database policy' USING ERRCODE = '22023';
            END IF;
            cutoff := transaction_timestamp() - make_interval(days => retain_days);
            -- DDL takes an exclusive lock for the duration of this transaction; rollback restores the trigger.
            ALTER TABLE public.audit_events DISABLE TRIGGER audit_events_history;
            WITH expired AS (
                SELECT "Id" FROM public.audit_events WHERE "OccurredAtUtc" < cutoff
                ORDER BY "OccurredAtUtc", "Id" LIMIT batch_size FOR UPDATE
            )
            DELETE FROM public.audit_events AS event USING expired WHERE event."Id" = expired."Id";
            GET DIAGNOSTICS removed = ROW_COUNT;
            ALTER TABLE public.audit_events ENABLE TRIGGER audit_events_history;
            IF removed > 0 THEN
                INSERT INTO public.audit_events ("Id", "ActorUserId", "Action", "EntityType", "EntityId", "OccurredAtUtc", "RequestId", "Changes")
                VALUES (gen_random_uuid(), NULL, 'audit.retention_purged', 'audit_retention', 'scheduled',
                    transaction_timestamp(), request_id, jsonb_build_object('count', removed, 'cutoffUtc', cutoff));
            END IF;
            RETURN removed;
        END $$;
        REVOKE ALL ON FUNCTION public.audit_retention_purge(integer, integer, text) FROM PUBLIC;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM public.audit_retention_policy) THEN
                RAISE EXCEPTION 'Configured audit retention policy cannot be dropped without an approved migration.' USING ERRCODE = '23514';
            END IF;
        END $$;
        DROP FUNCTION public.audit_retention_purge(integer, integer, text);
        DROP TABLE public.audit_retention_policy;
        """);
}
