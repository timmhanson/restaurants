using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestaurantFeedback.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BackupRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BackupRecords",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    By = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BackupRecords", x => x.Name);
                });

            // The copies made so far: the audit log says who or what made each one, which tells scheduled from ad-hoc.
            migrationBuilder.Sql(@"INSERT OR IGNORE INTO BackupRecords (Name, At, Kind, By)
                SELECT json_extract(a.Details, '$.name'), a.Timestamp,
                       CASE WHEN a.UserName LIKE 'Before the site started%' THEN 'start'
                            WHEN a.UserName IN ('Hourly backup', 'Nightly backup') THEN 'scheduled'
                            ELSE 'adhoc' END,
                       a.UserName
                FROM AuditLogs a
                WHERE a.Action = 'DatabaseBackedUp' AND json_valid(a.Details) AND json_extract(a.Details, '$.name') IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BackupRecords");
        }
    }
}
