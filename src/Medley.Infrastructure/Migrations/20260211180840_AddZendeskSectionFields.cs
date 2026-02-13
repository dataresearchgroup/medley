using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Medley.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddZendeskSectionFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "last_synced_zendesk_section_id",
                table: "articles",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "zendesk_section_id",
                table: "articles",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_articles_last_synced_zendesk_section_id",
                table: "articles",
                column: "last_synced_zendesk_section_id");

            migrationBuilder.CreateIndex(
                name: "ix_articles_zendesk_section_id",
                table: "articles",
                column: "zendesk_section_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_articles_last_synced_zendesk_section_id",
                table: "articles");

            migrationBuilder.DropIndex(
                name: "ix_articles_zendesk_section_id",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "last_synced_zendesk_section_id",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "zendesk_section_id",
                table: "articles");
        }
    }
}
