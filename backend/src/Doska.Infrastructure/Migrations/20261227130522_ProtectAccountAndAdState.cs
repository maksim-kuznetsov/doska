using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Doska.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ProtectAccountAndAdState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "password_version",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset[]>(
                name: "recent_ad_submissions",
                table: "users",
                type: "timestamp with time zone[]",
                nullable: false,
                defaultValueSql: "ARRAY[]::timestamp with time zone[]");

            migrationBuilder.AddColumn<bool>(
                name: "has_been_approved",
                table: "ads",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Существующие публикации могли пройти модерацию, включая объявления,
            // которые на момент миграции снова попали в очередь проверки.
            migrationBuilder.Sql("""
                UPDATE ads
                SET has_been_approved = TRUE
                WHERE published_at > TIMESTAMPTZ '0001-01-01 00:00:00+00';
                """);

            migrationBuilder.Sql("""
                WITH recent AS (
                    SELECT author_id, created_at,
                        ROW_NUMBER() OVER (PARTITION BY author_id ORDER BY created_at DESC, id DESC) AS submission_rank
                    FROM ads
                    WHERE created_at > CURRENT_TIMESTAMP - INTERVAL '24 hours'
                ), submissions AS (
                    SELECT author_id, ARRAY_AGG(created_at ORDER BY created_at DESC) AS submitted_at
                    FROM recent
                    WHERE submission_rank <= 5
                    GROUP BY author_id
                )
                UPDATE users
                SET recent_ad_submissions = submissions.submitted_at
                FROM submissions
                WHERE users.id = submissions.author_id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "password_version",
                table: "users");

            migrationBuilder.DropColumn(
                name: "recent_ad_submissions",
                table: "users");

            migrationBuilder.DropColumn(
                name: "has_been_approved",
                table: "ads");

        }
    }
}
