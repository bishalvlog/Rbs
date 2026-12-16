using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rbs.Migrations.SqlServer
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
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReferenceId = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    CorrelationId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    ErrorType = table.Column<byte>(type: "tinyint", nullable: false),
                    Severity = table.Column<byte>(type: "tinyint", nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    Source = table.Column<byte>(type: "tinyint", nullable: false),
                    Fingerprint = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    UserMessage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(max)", maxLength: -1, nullable: false),
                    ExceptionType = table.Column<string>(type: "varchar(300)", unicode: false, maxLength: 300, nullable: true),
                    InnerException = table.Column<string>(type: "nvarchar(max)", maxLength: -1, nullable: true),
                    StackTrace = table.Column<string>(type: "nvarchar(max)", maxLength: -1, nullable: true),
                    Module = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    ClassName = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: true),
                    MethodName = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: true),
                    PageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    HttpMethod = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: true),
                    Endpoint = table.Column<string>(type: "varchar(300)", unicode: false, maxLength: 300, nullable: true),
                    StatusCode = table.Column<int>(type: "int", nullable: true),
                    QueryParams = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RequestBody = table.Column<string>(type: "nvarchar(max)", maxLength: -1, nullable: true),
                    DurationMs = table.Column<int>(type: "int", nullable: true),
                    UserId = table.Column<int>(type: "int", nullable: true),
                    UserRole = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    OutletId = table.Column<int>(type: "int", nullable: true),
                    IpAddress = table.Column<string>(type: "varchar(45)", unicode: false, maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Environment = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    AppVersion = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    ResolvedBy = table.Column<int>(type: "int", nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResolutionNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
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
            migrationBuilder.Sql(@"CREATE TRIGGER [dbo].[TR_ErrorLogs_Protect] ON [dbo].[ErrorLogs]
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted)
    BEGIN
        IF EXISTS (SELECT 1 FROM deleted WHERE [CreatedAt] >= DATEADD(MONTH, -3, SYSUTCDATETIME()))
            THROW 51001, 'ErrorLogs rows younger than 3 months cannot be deleted.', 1;
        RETURN;
    END;
    IF EXISTS (
        SELECT [ErrorLogId], [ReferenceId], [CorrelationId], [ErrorType], [Severity], [ErrorCode], [Source], [Fingerprint], [UserMessage],
               [ErrorMessage], [ExceptionType], [InnerException], [StackTrace], [Module], [ClassName], [MethodName], [HttpMethod], [Endpoint],
               [StatusCode], [QueryParams], [RequestBody], [DurationMs], [UserId], [UserRole], [OutletId], [IpAddress], [UserAgent],
               [Environment], [AppVersion], [CreatedAt]
        FROM inserted
        EXCEPT
        SELECT [ErrorLogId], [ReferenceId], [CorrelationId], [ErrorType], [Severity], [ErrorCode], [Source], [Fingerprint], [UserMessage],
               [ErrorMessage], [ExceptionType], [InnerException], [StackTrace], [Module], [ClassName], [MethodName], [HttpMethod], [Endpoint],
               [StatusCode], [QueryParams], [RequestBody], [DurationMs], [UserId], [UserRole], [OutletId], [IpAddress], [UserAgent],
               [Environment], [AppVersion], [CreatedAt]
        FROM deleted)
        THROW 51002, 'ErrorLogs details cannot be changed; only the status and resolution can.', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.[ErrorLogId] = i.[ErrorLogId]
               WHERE d.[PageUrl] IS NOT NULL AND (i.[PageUrl] IS NULL OR i.[PageUrl] <> d.[PageUrl]))
        THROW 51003, 'ErrorLogs PageUrl can only be filled when it is empty.', 1;
END");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [dbo].[TR_ErrorLogs_Protect]");
            migrationBuilder.DropTable(
                name: "ErrorLogs");
        }
    }
}
