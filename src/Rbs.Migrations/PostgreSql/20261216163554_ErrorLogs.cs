using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rbs.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class ErrorLogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ErrorLogs",
                columns: table => new
                {
                    ErrorLogId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ReferenceId = table.Column<string>(type: "citext", unicode: false, maxLength: 10, nullable: false),
                    CorrelationId = table.Column<string>(type: "citext", unicode: false, maxLength: 64, nullable: true),
                    ErrorType = table.Column<byte>(type: "smallint", nullable: false),
                    Severity = table.Column<byte>(type: "smallint", nullable: false),
                    ErrorCode = table.Column<string>(type: "citext", unicode: false, maxLength: 50, nullable: true),
                    Source = table.Column<byte>(type: "smallint", nullable: false),
                    Fingerprint = table.Column<string>(type: "citext", unicode: false, maxLength: 16, nullable: true),
                    UserMessage = table.Column<string>(type: "citext", maxLength: 500, nullable: true),
                    ErrorMessage = table.Column<string>(type: "citext", maxLength: -1, nullable: false),
                    ExceptionType = table.Column<string>(type: "citext", unicode: false, maxLength: 300, nullable: true),
                    InnerException = table.Column<string>(type: "citext", maxLength: -1, nullable: true),
                    StackTrace = table.Column<string>(type: "citext", maxLength: -1, nullable: true),
                    Module = table.Column<string>(type: "citext", unicode: false, maxLength: 50, nullable: true),
                    ClassName = table.Column<string>(type: "citext", unicode: false, maxLength: 200, nullable: true),
                    MethodName = table.Column<string>(type: "citext", unicode: false, maxLength: 200, nullable: true),
                    PageUrl = table.Column<string>(type: "citext", maxLength: 500, nullable: true),
                    HttpMethod = table.Column<string>(type: "citext", unicode: false, maxLength: 10, nullable: true),
                    Endpoint = table.Column<string>(type: "citext", unicode: false, maxLength: 300, nullable: true),
                    StatusCode = table.Column<int>(type: "integer", nullable: true),
                    QueryParams = table.Column<string>(type: "citext", maxLength: 2000, nullable: true),
                    RequestBody = table.Column<string>(type: "citext", maxLength: -1, nullable: true),
                    DurationMs = table.Column<int>(type: "integer", nullable: true),
                    UserId = table.Column<int>(type: "integer", nullable: true),
                    UserRole = table.Column<string>(type: "citext", maxLength: 100, nullable: true),
                    OutletId = table.Column<int>(type: "integer", nullable: true),
                    IpAddress = table.Column<string>(type: "citext", unicode: false, maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "citext", maxLength: 500, nullable: true),
                    Environment = table.Column<string>(type: "citext", unicode: false, maxLength: 30, nullable: false),
                    AppVersion = table.Column<string>(type: "citext", unicode: false, maxLength: 50, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Status = table.Column<byte>(type: "smallint", nullable: false, defaultValue: (byte)1),
                    ResolvedBy = table.Column<int>(type: "integer", nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ResolutionNote = table.Column<string>(type: "citext", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ErrorLogs", x => x.ErrorLogId);
                    table.ForeignKey(
                        name: "FK_ErrorLogs_Users_ResolvedBy",
                        column: x => x.ResolvedBy,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ErrorLogs_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_CorrelationId",
                table: "ErrorLogs",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_CreatedAt",
                table: "ErrorLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_ErrorType_CreatedAt",
                table: "ErrorLogs",
                columns: new[] { "ErrorType", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_Module",
                table: "ErrorLogs",
                column: "Module");

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_ReferenceId",
                table: "ErrorLogs",
                column: "ReferenceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_ResolvedBy",
                table: "ErrorLogs",
                column: "ResolvedBy");

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_Severity_CreatedAt",
                table: "ErrorLogs",
                columns: new[] { "Severity", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_Status_CreatedAt",
                table: "ErrorLogs",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ErrorLogs_UserId",
                table: "ErrorLogs",
                column: "UserId");

            // the original details never change and recent rows are never deleted, not even by direct SQL
            // (docs/specs/error-logging.md AC27, AC32). Only Status, ResolvedBy, ResolvedAt and ResolutionNote may change,
            // and an empty PageUrl may be filled once (E7). Rows older than 3 months may be deleted (the clean-up job).
            migrationBuilder.Sql(@"CREATE FUNCTION ""FN_ErrorLogs_Protect""() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.""CreatedAt"" >= (now() AT TIME ZONE 'UTC') - interval '3 months' THEN
            RAISE EXCEPTION 'ErrorLogs rows younger than 3 months cannot be deleted.';
        END IF;
        RETURN OLD;
    END IF;
    IF (NEW.""ErrorLogId"", NEW.""ReferenceId"", NEW.""CorrelationId"", NEW.""ErrorType"", NEW.""Severity"", NEW.""ErrorCode"", NEW.""Source"",
        NEW.""Fingerprint"", NEW.""UserMessage"", NEW.""ErrorMessage"", NEW.""ExceptionType"", NEW.""InnerException"", NEW.""StackTrace"",
        NEW.""Module"", NEW.""ClassName"", NEW.""MethodName"", NEW.""HttpMethod"", NEW.""Endpoint"", NEW.""StatusCode"", NEW.""QueryParams"",
        NEW.""RequestBody"", NEW.""DurationMs"", NEW.""UserId"", NEW.""UserRole"", NEW.""OutletId"", NEW.""IpAddress"", NEW.""UserAgent"",
        NEW.""Environment"", NEW.""AppVersion"", NEW.""CreatedAt"")
       IS DISTINCT FROM
       (OLD.""ErrorLogId"", OLD.""ReferenceId"", OLD.""CorrelationId"", OLD.""ErrorType"", OLD.""Severity"", OLD.""ErrorCode"", OLD.""Source"",
        OLD.""Fingerprint"", OLD.""UserMessage"", OLD.""ErrorMessage"", OLD.""ExceptionType"", OLD.""InnerException"", OLD.""StackTrace"",
        OLD.""Module"", OLD.""ClassName"", OLD.""MethodName"", OLD.""HttpMethod"", OLD.""Endpoint"", OLD.""StatusCode"", OLD.""QueryParams"",
        OLD.""RequestBody"", OLD.""DurationMs"", OLD.""UserId"", OLD.""UserRole"", OLD.""OutletId"", OLD.""IpAddress"", OLD.""UserAgent"",
        OLD.""Environment"", OLD.""AppVersion"", OLD.""CreatedAt"") THEN
        RAISE EXCEPTION 'ErrorLogs details cannot be changed; only the status and resolution can.';
    END IF;
    IF OLD.""PageUrl"" IS NOT NULL AND NEW.""PageUrl"" IS DISTINCT FROM OLD.""PageUrl"" THEN
        RAISE EXCEPTION 'ErrorLogs PageUrl can only be filled when it is empty.';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER ""TR_ErrorLogs_Protect"" BEFORE UPDATE OR DELETE ON ""ErrorLogs""
FOR EACH ROW EXECUTE FUNCTION ""FN_ErrorLogs_Protect""();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS ""TR_ErrorLogs_Protect"" ON ""ErrorLogs"";
DROP FUNCTION IF EXISTS ""FN_ErrorLogs_Protect""();");
            migrationBuilder.DropTable(
                name: "ErrorLogs");
        }
    }
}
