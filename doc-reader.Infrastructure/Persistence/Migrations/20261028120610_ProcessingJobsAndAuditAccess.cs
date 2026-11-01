using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace doc_reader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProcessingJobsAndAuditAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_group_access",
                columns: table => new
                {
                    AuditEventId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_group_access", x => new { x.AuditEventId, x.GroupId });
                    table.ForeignKey(
                        name: "FK_audit_group_access_audit_events_AuditEventId",
                        column: x => x.AuditEventId,
                        principalTable: "audit_events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_audit_group_access_groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "audit_user_access",
                columns: table => new
                {
                    AuditEventId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_user_access", x => new { x.AuditEventId, x.UserId });
                    table.ForeignKey(
                        name: "FK_audit_user_access_audit_events_AuditEventId",
                        column: x => x.AuditEventId,
                        principalTable: "audit_events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_audit_user_access_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "processing_jobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    KnowledgeSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    PreviousJobId = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExtractionKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DocumentAccessVersion = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FinishedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClaimToken = table.Column<Guid>(type: "uuid", nullable: true),
                    Warnings = table.Column<string[]>(type: "text[]", nullable: false),
                    Failure = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    IndexedFragments = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_processing_jobs", x => x.Id);
                    table.UniqueConstraint("AK_processing_jobs_DocumentId_Id", x => new { x.DocumentId, x.Id });
                    table.CheckConstraint("CK_processing_jobs_attempt", "(\"Attempt\" = 1 AND \"PreviousJobId\" IS NULL) OR (\"Attempt\" > 1 AND \"PreviousJobId\" IS NOT NULL)");
                    table.CheckConstraint("CK_processing_jobs_failure", "\"Failure\" IS NULL OR \"Failure\" IN ('ExtractionFailed','NoReadableText','DocumentChanged','AccessRevoked','EmbeddingUnavailable','IndexUnavailable','ProcessingFailed')");
                    table.CheckConstraint("CK_processing_jobs_kind", "\"Kind\" = 'document_indexing'");
                    table.CheckConstraint("CK_processing_jobs_snapshot", "\"ContentHash\" ~ '^[0-9a-f]{64}$' AND \"ExtractionKey\" ~ '^[0-9a-f]{64}$' AND \"DocumentAccessVersion\" > 0");
                    table.CheckConstraint("CK_processing_jobs_state", "(\"Status\" = 'Queued' AND \"StartedAtUtc\" IS NULL AND \"FinishedAtUtc\" IS NULL AND \"ClaimToken\" IS NULL AND \"Failure\" IS NULL AND \"IndexedFragments\" IS NULL AND cardinality(\"Warnings\") = 0)\nOR (\"Status\" = 'Processing' AND \"StartedAtUtc\" IS NOT NULL AND \"FinishedAtUtc\" IS NULL AND \"ClaimToken\" IS NOT NULL AND \"Failure\" IS NULL AND \"IndexedFragments\" IS NULL AND cardinality(\"Warnings\") = 0)\nOR (\"Status\" IN ('Succeeded','SucceededWithWarnings') AND \"StartedAtUtc\" IS NOT NULL AND \"FinishedAtUtc\" IS NOT NULL AND \"ClaimToken\" IS NOT NULL AND \"Failure\" IS NULL AND \"IndexedFragments\" >= 0 AND \"IndexedFragments\" IS NOT NULL\n    AND ((\"Status\" = 'Succeeded' AND cardinality(\"Warnings\") = 0) OR (\"Status\" = 'SucceededWithWarnings' AND cardinality(\"Warnings\") > 0)))\nOR (\"Status\" = 'Failed' AND \"FinishedAtUtc\" IS NOT NULL AND \"Failure\" IS NOT NULL AND \"IndexedFragments\" IS NULL AND cardinality(\"Warnings\") = 0\n    AND ((\"StartedAtUtc\" IS NULL AND \"ClaimToken\" IS NULL) OR (\"StartedAtUtc\" IS NOT NULL AND \"ClaimToken\" IS NOT NULL)))");
                    table.CheckConstraint("CK_processing_jobs_times", "(\"StartedAtUtc\" IS NULL OR \"StartedAtUtc\" >= \"CreatedAtUtc\") AND (\"FinishedAtUtc\" IS NULL OR \"FinishedAtUtc\" >= COALESCE(\"StartedAtUtc\", \"CreatedAtUtc\"))");
                    table.CheckConstraint("CK_processing_jobs_warnings", "\"Warnings\" <@ ARRAY['ExtractionWarning','MissingLocationMetadata']::text[] AND array_position(\"Warnings\", NULL) IS NULL");
                    table.ForeignKey(
                        name: "FK_processing_jobs_documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_processing_jobs_knowledge_sources_KnowledgeSourceId",
                        column: x => x.KnowledgeSourceId,
                        principalTable: "knowledge_sources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_processing_jobs_processing_jobs_DocumentId_PreviousJobId",
                        columns: x => new { x.DocumentId, x.PreviousJobId },
                        principalTable: "processing_jobs",
                        principalColumns: new[] { "DocumentId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_processing_jobs_users_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_EntityType_EntityId_OccurredAtUtc_Id",
                table: "audit_events",
                columns: new[] { "EntityType", "EntityId", "OccurredAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_audit_group_access_GroupId",
                table: "audit_group_access",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_audit_user_access_UserId",
                table: "audit_user_access",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_processing_jobs_DocumentId",
                table: "processing_jobs",
                column: "DocumentId",
                unique: true,
                filter: "\"Status\" IN ('Queued','Processing')");

            migrationBuilder.CreateIndex(
                name: "IX_processing_jobs_DocumentId_Attempt",
                table: "processing_jobs",
                columns: new[] { "DocumentId", "Attempt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_processing_jobs_DocumentId_PreviousJobId",
                table: "processing_jobs",
                columns: new[] { "DocumentId", "PreviousJobId" });

            migrationBuilder.CreateIndex(
                name: "IX_processing_jobs_KnowledgeSourceId",
                table: "processing_jobs",
                column: "KnowledgeSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_processing_jobs_PreviousJobId",
                table: "processing_jobs",
                column: "PreviousJobId",
                unique: true,
                filter: "\"PreviousJobId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_processing_jobs_RequestedByUserId",
                table: "processing_jobs",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_processing_jobs_Status_CreatedAtUtc_Id",
                table: "processing_jobs",
                columns: new[] { "Status", "CreatedAtUtc", "Id" });
            migrationBuilder.Sql("""
                CREATE FUNCTION guard_processing_job_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'Processing history cannot be deleted without an approved retention procedure.' USING ERRCODE = '23514'; END IF;
                    IF NEW IS NOT DISTINCT FROM OLD THEN RETURN NEW; END IF;
                    IF OLD."RequestedByUserId" IS NOT NULL AND NEW."RequestedByUserId" IS NULL
                       AND (to_jsonb(NEW) - 'RequestedByUserId') = (to_jsonb(OLD) - 'RequestedByUserId') THEN RETURN NEW; END IF;
                    IF (to_jsonb(NEW) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments'])
                       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['Status','StartedAtUtc','FinishedAtUtc','ClaimToken','Warnings','Failure','IndexedFragments'])
                       OR NOT ((OLD."Status" = 'Queued' AND NEW."Status" IN ('Processing','Failed'))
                           OR (OLD."Status" = 'Processing' AND NEW."Status" IN ('Succeeded','SucceededWithWarnings','Failed')))
                       OR (OLD."Status" = 'Processing' AND (NEW."ClaimToken" IS DISTINCT FROM OLD."ClaimToken" OR NEW."StartedAtUtc" IS DISTINCT FROM OLD."StartedAtUtc"))
                    THEN RAISE EXCEPTION 'Invalid processing transition or immutable snapshot change.' USING ERRCODE = '23514'; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER processing_jobs_history BEFORE UPDATE OR DELETE ON processing_jobs FOR EACH ROW EXECUTE FUNCTION guard_processing_job_history();
                CREATE FUNCTION guard_audit_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        IF NEW IS NOT DISTINCT FROM OLD THEN RETURN NEW; END IF;
                        IF OLD."ActorUserId" IS NOT NULL AND NEW."ActorUserId" IS NULL
                           AND (to_jsonb(NEW) - 'ActorUserId') = (to_jsonb(OLD) - 'ActorUserId') THEN RETURN NEW; END IF;
                    END IF;
                    RAISE EXCEPTION 'Audit events are append-only.' USING ERRCODE = '23514';
                END $$;
                CREATE TRIGGER audit_events_history BEFORE UPDATE OR DELETE ON audit_events FOR EACH ROW EXECUTE FUNCTION guard_audit_history();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE processing_jobs, audit_user_access, audit_group_access, audit_events IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM processing_jobs) OR EXISTS (SELECT 1 FROM audit_user_access) OR EXISTS (SELECT 1 FROM audit_group_access)
                       OR EXISTS (SELECT 1 FROM audit_events WHERE "EntityType" = 'processing_job' OR "Action" = 'audit.access_replaced')
                    THEN RAISE EXCEPTION 'Processing history or audit assignments exist. Restore an approved backup rather than dropping history.' USING ERRCODE = '23514'; END IF;
                END $$;
                DROP TRIGGER processing_jobs_history ON processing_jobs;
                DROP FUNCTION guard_processing_job_history();
                DROP TRIGGER audit_events_history ON audit_events;
                DROP FUNCTION guard_audit_history();
                """);
            migrationBuilder.DropTable(
                name: "audit_group_access");

            migrationBuilder.DropTable(
                name: "audit_user_access");

            migrationBuilder.DropTable(
                name: "processing_jobs");

            migrationBuilder.DropIndex(
                name: "IX_audit_events_EntityType_EntityId_OccurredAtUtc_Id",
                table: "audit_events");
        }
    }
}
